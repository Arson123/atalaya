using System.Runtime.InteropServices;
using Atalaya.Core;
using Atalaya.Linux;

namespace Atalaya.Service.Linux;

/// <summary>Los dos servicios de systemd. Si fallan, terminan con un error y systemd los reinicia.</summary>
internal static class Service
{
    // Evita que una ráfaga de avisos ejecute un ciclo tras otro.
    private static readonly TimeSpan MinimumPause = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SocketRetryDelay = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SmartTimeoutPerDevice = TimeSpan.FromSeconds(60);

    /// <summary>Servicio principal, sin permisos especiales.</summary>
    public static Task<int> RunCollectorAsync() => RunAsync(async (config, stop) =>
    {
        using var history = new HistoryStore(LinuxPaths.History);
        var cycle = new CollectorCycle(
            config, history, LinuxPaths.SmartReport, LinuxPaths.Logs, AtalayaInfo.Version,
            new LinuxRules(config, history, AtalayaInfo.Version),
            (name, token) => Plugins.RunIsolatedAsync(name, config, token), LinuxPaths.BmcReport,
            LinuxPaths.Metrics);

        // Hasta terminar el primer ciclo está vacío, y los clientes lo muestran como Unknown.
        var snapshot = "";
        var server = ServeWithRetryAsync(() => snapshot, stop);

        // El lector reescribe su informe en cuanto rasdaemon recibe un error: así se evalúa sin esperar al ciclo.
        var newData = new SemaphoreSlim(0, 1);
        using var watcher = WatchReaderReport(() => Signal(newData));
        var interval = TimeSpan.FromSeconds(config.FastIntervalSeconds);
        while (true)
        {
            snapshot = (await cycle.RunAsync(DateTimeOffset.UtcNow, isSubscribed: true, stop)).ToJson();
            if (server.IsFaulted)
                await server;

            await Task.Delay(MinimumPause, stop);
            await newData.WaitAsync(interval - MinimumPause, stop);
        }
    });

    /// <summary>Lector con permisos: smartctl, SMBIOS y rasdaemon. No recibe órdenes ni usa la red.</summary>
    public static Task<int> RunReaderAsync() => RunAsync(async (config, stop) =>
    {
        var newEntry = new SemaphoreSlim(0, 1);
        JournalWatcher? watcher = null;
        var watcherFailed = true;
        var nextSmart = DateTimeOffset.MinValue;
        try
        {
            while (true)
            {
                if (watcherFailed)
                {
                    watcher?.Dispose();
                    watcherFailed = false;
                    watcher = JournalWatcher.TryStart(() => Signal(newEntry), () => watcherFailed = true);
                    watcherFailed |= watcher is null;
                }

                // Se usa la hora de inicio para que los datos no parezcan más recientes de lo que son.
                var time = DateTimeOffset.UtcNow;
                var rasdaemon = await Rasdaemon.ReadAsync(stop);
                // Sin suscripción, un error podría tardar un ciclo en verse: cuenta como fallo de lectura.
                ReaderReportFile.Write(
                    LinuxPaths.ReaderReport,
                    new(time, LinuxMemory.ReadSmbios(), watcherFailed ? rasdaemon with { Events = null } : rasdaemon));

                if (time >= nextSmart)
                {
                    SmartReport.Write(LinuxPaths.SmartReport, new(time, await ReadSmartAsync(stop)));
                    nextSmart = time.AddSeconds(config.SmartIntervalSeconds);
                }

                await Task.Delay(MinimumPause, stop);
                await newEntry.WaitAsync(TimeSpan.FromSeconds(config.FastIntervalSeconds) - MinimumPause, stop);
            }
        }
        finally
        {
            watcher?.Dispose();
        }
    });

    /// <summary>Servicio del BMC: el único con red, limitada por systemd a la IP del BMC, y con la credencial.</summary>
    public static Task<int> RunBmcAsync() => RunAsync((_, stop) => Core.Redfish.BmcService.RunAsync(
        () => AtalayaConfig.Parse(File.ReadAllText(LinuxPaths.Config), LinuxRules.RequiredMetrics),
        // systemd solo la descifra para este servicio, en una carpeta propia.
        () => LinuxBmcSecret.Load(Environment.GetEnvironmentVariable("CREDENTIALS_DIRECTORY")),
        LinuxPaths.BmcReport,
        stop));

    /// <summary>Envía el estado a la consola central: el único con su token y con red solo hacia ella.</summary>
    public static Task<int> RunUplinkAsync() => RunAsync((_, stop) => Core.Central.UplinkService.RunAsync(
        () => AtalayaConfig.Parse(File.ReadAllText(LinuxPaths.Config), LinuxRules.RequiredMetrics),
        () => LinuxSecret.Load(Environment.GetEnvironmentVariable("CREDENTIALS_DIRECTORY"), "console") is { } token
            ? System.Text.Encoding.UTF8.GetString(token)
            : null,
        async _ => SnapshotSocket.FindUid(LinuxPaths.ServiceUser) is { } uid
            ? await SnapshotSocket.ReadAsync(LinuxPaths.Socket, uid, TimeSpan.FromSeconds(5))
            : null,
        Console.Error.WriteLine,
        stop));

    private static async Task<IReadOnlyList<SmartctlResult>?> ReadSmartAsync(CancellationToken stop)
    {
        if (!await Protection.IsProtectedAsync(LinuxPaths.Smartctl, stop))
        {
            Console.Error.WriteLine("No se ejecutó smartctl: falta, no está protegido o no se pudo comprobar.");
            return null;
        }

        var results = await SmartctlRunner.ReadAllAsync(
            LinuxPaths.Smartctl, SmartTimeoutPerDevice, stop, detectSata: true);
        if (results is null)
            Console.Error.WriteLine("smartctl no pudo detectar los discos.");
        foreach (var problem in (results ?? []).Select(SmartLog.Describe).OfType<string>())
            Console.Error.WriteLine(problem);
        return results;
    }

    private static async Task<int> RunAsync(Func<AtalayaConfig, CancellationToken, Task> run)
    {
        using var stop = new CancellationTokenSource();
        using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            stop.Cancel();
        });
        try
        {
            var config = AtalayaConfig.Parse(
                await File.ReadAllTextAsync(LinuxPaths.Config, stop.Token), LinuxRules.RequiredMetrics);
            await run(config, stop.Token);
            return 0;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // systemd pidió detener el servicio.
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Atalaya se detuvo por un error: {e.Message}");
            return 1;
        }
    }

    /// <summary>Si el socket falla, lo vuelve a intentar: los clientes se quedan sin datos, pero la vigilancia sigue.</summary>
    private static async Task ServeWithRetryAsync(Func<string> getSnapshot, CancellationToken stop)
    {
        var reported = false;
        while (true)
        {
            try
            {
                await SnapshotSocket.ServeAsync(LinuxPaths.Socket, getSnapshot, stop);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                if (!reported)
                    Console.Error.WriteLine($"No se pueden enviar datos a los clientes; se volverá a intentar: {e.Message}");
                reported = true;
            }

            await Task.Delay(SocketRetryDelay, stop);
        }
    }

    private static FileSystemWatcher? WatchReaderReport(Action onChange)
    {
        try
        {
            var watcher = new FileSystemWatcher(
                Path.GetDirectoryName(LinuxPaths.ReaderReport)!, Path.GetFileName(LinuxPaths.ReaderReport));
            watcher.Created += (_, _) => onChange();
            watcher.Renamed += (_, _) => onChange();
            watcher.Changed += (_, _) => onChange();
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // Sin aviso, los datos del lector se leen en el ciclo normal.
            Console.Error.WriteLine($"No se puede vigilar el informe del lector: {e.Message}");
            return null;
        }
    }

    private static void Signal(SemaphoreSlim semaphore)
    {
        try
        {
            semaphore.Release();
        }
        catch (SemaphoreFullException)
        {
            // Ya hay un ciclo pendiente, que también leerá estos datos.
        }
    }
}
