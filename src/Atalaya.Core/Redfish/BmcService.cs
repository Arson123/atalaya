namespace Atalaya.Core.Redfish;

/// <summary>
/// Bucle del servicio del BMC, igual en Windows y Linux. Es el único proceso con red y con la credencial; deja un
/// informe para el servicio principal, que sigue sin red.
/// </summary>
public static class BmcService
{
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(300);

    // Margen para escribir el informe antes del siguiente ciclo.
    private static readonly TimeSpan Margin = TimeSpan.FromSeconds(10);

    public delegate RedfishClient CreateClient(BmcSettings settings, BmcCredential credential);

    /// <param name="loadConfig">Se vuelve a leer en cada ciclo, para aplicar los cambios del administrador.</param>
    /// <param name="loadCredential">Null si no hay credencial guardada.</param>
    public static async Task RunAsync(
        Func<AtalayaConfig> loadConfig, Func<BmcCredential?> loadCredential, string reportPath, CancellationToken stop)
    {
        while (true)
        {
            var delay = await RunOnceAsync(
                loadConfig().Bmc, loadCredential(), reportPath, DateTimeOffset.UtcNow,
                (settings, credential) => new RedfishClient(settings, credential), stop);
            await Task.Delay(delay, stop);
        }
    }

    /// <summary>Lee el BMC una vez y devuelve cuánto esperar hasta la siguiente.</summary>
    public static async Task<TimeSpan> RunOnceAsync(
        BmcSettings? settings,
        BmcCredential? credential,
        string reportPath,
        DateTimeOffset now,
        CreateClient createClient,
        CancellationToken stop)
    {
        if (settings is null || credential is null)
        {
            // Sin BMC o sin credencial no se conecta, y un informe anterior no debe parecer actual.
            File.Delete(reportPath);
            return settings is null ? DefaultInterval : TimeSpan.FromSeconds(settings.IntervalSeconds);
        }

        var interval = TimeSpan.FromSeconds(settings.IntervalSeconds);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(interval - Margin);
        RedfishWalk walk;
        using (var client = createClient(settings, credential))
        {
            try
            {
                walk = await RedfishWalker.WalkAsync(client.GetAsync, deadline.Token);
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested)
            {
                walk = new("el BMC no terminó de responder dentro del intervalo", false, false, [], []);
            }
        }

        BmcReport.Write(reportPath, BmcReport.From(now, walk));
        return interval;
    }
}
