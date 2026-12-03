namespace Atalaya.Core.Central;

/// <summary>
/// Bucle del servicio que envía el estado a la consola central, igual en Windows y Linux. Lee el estado por el canal
/// local de la app y es el único con el token. Si la consola falla, la vigilancia del equipo no se ve afectada.
/// </summary>
public static class UplinkService
{
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(60);

    public delegate ConsoleClient CreateClient(ConsoleSettings settings, string token);

    /// <param name="loadConfig">Se vuelve a leer en cada ciclo.</param>
    /// <param name="readSnapshot">Lee el estado por el canal local; null si no se pudo.</param>
    public static async Task RunAsync(
        Func<AtalayaConfig> loadConfig,
        Func<string?> loadToken,
        Func<CancellationToken, Task<string?>> readSnapshot,
        Action<string> log,
        CancellationToken stop)
    {
        while (true)
        {
            var delay = await RunOnceAsync(
                loadConfig().Console, loadToken(), readSnapshot, (settings, token) => new ConsoleClient(settings, token),
                log, stop);
            await Task.Delay(delay, stop);
        }
    }

    /// <summary>Envía el estado una vez y devuelve cuánto esperar hasta el siguiente envío.</summary>
    public static async Task<TimeSpan> RunOnceAsync(
        ConsoleSettings? settings,
        string? token,
        Func<CancellationToken, Task<string?>> readSnapshot,
        CreateClient createClient,
        Action<string> log,
        CancellationToken stop)
    {
        if (settings is null || token is null || !ConsoleToken.IsValid(token))
            return settings is null ? DefaultInterval : TimeSpan.FromSeconds(settings.IntervalSeconds);

        var interval = TimeSpan.FromSeconds(settings.IntervalSeconds);
        if (await readSnapshot(stop) is not { Length: > 0 } snapshot)
        {
            log("No se envió nada: no se pudo leer el estado del servicio principal.");
            return interval;
        }

        using var client = createClient(settings, token);
        if (await client.SendAsync(snapshot, stop) is { } error)
            log($"No se envió el estado a la consola: {error}.");
        return interval;
    }
}
