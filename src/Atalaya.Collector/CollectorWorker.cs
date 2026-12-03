using Atalaya.Core;
using Atalaya.Windows;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Atalaya.Collector;

internal sealed class CollectorWorker(ILogger<CollectorWorker> logger) : BackgroundService
{
    // Evita que una ráfaga de eventos ejecute un ciclo tras otro.
    private static readonly TimeSpan MinimumPause = TimeSpan.FromSeconds(5);

    // Guardar el consumo en cada ciclo añadiría escrituras innecesarias al disco.
    private const decimal UsageSaveSeconds = 600;

    private static readonly TimeSpan PipeRetryDelay = TimeSpan.FromSeconds(10);

    private bool _pipeFailed;

    // Hasta terminar el primer ciclo está vacío, y la app lo muestra como Unknown.
    private volatile string _snapshot = "";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Libera el hilo para que Windows no espere a que termine el primer ciclo.
            await Task.Yield();
            // Empieza antes de ejecutar los lectores, para incluir su consumo.
            using var usage = ResourceUsage.TryStart();
            if (usage is null)
                logger.LogWarning("No se puede medir el consumo. La vigilancia continúa.");

            var config = AtalayaConfig.Parse(await File.ReadAllTextAsync(AtalayaPaths.Config, stoppingToken));
            using var history = new HistoryStore(AtalayaPaths.History);

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            Task[] tasks =
            [
                SnapshotPipe.ServeWithRetryAsync(
                    SnapshotPipe.DefaultName, () => _snapshot, ReportPipeFailure, PipeRetryDelay, stop.Token),
                RunCyclesAsync(config, history, usage, stop.Token),
            ];
            try
            {
                // Si falla una parte, se detiene todo el servicio.
                await await Task.WhenAny(tasks);
            }
            finally
            {
                // El historial no se puede cerrar hasta que termine el ciclo en curso.
                await stop.CancelAsync();
                await Task.WhenAll(tasks).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                // Guarda lo medido desde la última vez.
                if (usage?.Read(AtalayaInfo.Version) is { } sample)
                    history.SaveUsage(UsageServices.Collector, sample);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Windows pidió detener el servicio.
        }
        catch (Exception e)
        {
            logger.LogCritical(e, "Atalaya se detuvo por un error: {Message}", e.Message);
            // Windows solo reinicia el servicio si termina con un código de error.
            Environment.Exit(1);
        }
    }

    private async Task RunCyclesAsync(
        AtalayaConfig config, HistoryStore history, ResourceUsage? usage, CancellationToken cancellationToken)
    {
        var cycle = new CollectorCycle(
            config, history, AtalayaPaths.SmartReport, AtalayaPaths.Logs, AtalayaInfo.Version,
            new WindowsRules(config, history, AtalayaInfo.Version), Plugins.RunIsolatedAsync, AtalayaPaths.BmcReport,
            AtalayaPaths.Metrics);
        var interval = TimeSpan.FromSeconds(config.FastIntervalSeconds);

        // No se libera porque un evento tardío todavía podría usarlo.
        var newEvent = new SemaphoreSlim(0, 1);
        using var subscriptions = new EventSubscriptions(() => Signal(newEvent));

        var nextUsageSave = 0m;
        while (true)
        {
            // Las suscripciones empiezan antes de leer el registro para no perder eventos.
            var isSubscribed = subscriptions.EnsureStarted();
            var snapshot = await cycle.RunAsync(DateTimeOffset.UtcNow, isSubscribed, cancellationToken);
            _snapshot = snapshot.ToJson();

            if (usage?.Read(AtalayaInfo.Version) is { } sample && sample.ActiveSeconds >= nextUsageSave)
            {
                history.SaveUsage(UsageServices.Collector, sample);
                nextUsageSave = sample.ActiveSeconds + UsageSaveSeconds;
            }

            await Task.Delay(MinimumPause, cancellationToken);
            await newEvent.WaitAsync(interval - MinimumPause, cancellationToken);
        }
    }

    private void ReportPipeFailure(Exception e)
    {
        // Solo se registra la primera vez, para no llenar el registro de Windows.
        if (_pipeFailed)
            return;

        _pipeFailed = true;
        logger.LogError(e, "No se pueden enviar datos a la app. La vigilancia continúa y se volverá a intentar.");
    }

    private static void Signal(SemaphoreSlim semaphore)
    {
        try
        {
            semaphore.Release();
        }
        catch (SemaphoreFullException)
        {
            // Ya hay un ciclo pendiente, que también leerá este evento.
        }
    }
}
