using Atalaya.Core;
using Atalaya.Windows;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Atalaya.Collector;

internal sealed class CollectorWorker(ILogger<CollectorWorker> logger) : BackgroundService
{
    // Evita que una ráfaga de eventos ejecute un ciclo tras otro.
    private static readonly TimeSpan MinimumPause = TimeSpan.FromSeconds(5);

    // Hasta terminar el primer ciclo está vacío, y la app lo muestra como Unknown.
    private volatile string _snapshot = "";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Libera el hilo para que Windows no espere a que termine el primer ciclo.
            await Task.Yield();
            var config = AtalayaConfig.Parse(await File.ReadAllTextAsync(AtalayaPaths.Config, stoppingToken));
            using var history = new HistoryStore(AtalayaPaths.History);

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            Task[] tasks =
            [
                SnapshotPipe.ServeAsync(SnapshotPipe.DefaultName, () => _snapshot, stop.Token),
                RunCyclesAsync(config, history, stop.Token),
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

    private async Task RunCyclesAsync(AtalayaConfig config, HistoryStore history, CancellationToken cancellationToken)
    {
        var cycle = new CollectorCycle(
            config, history, AtalayaPaths.SmartReport, AtalayaPaths.Logs, AtalayaInfo.Version,
            Plugins.RunIsolatedAsync);
        var interval = TimeSpan.FromSeconds(config.FastIntervalSeconds);

        // No se libera porque un evento tardío todavía podría usarlo.
        var newEvent = new SemaphoreSlim(0, 1);
        using var subscriptions = new EventSubscriptions(() => Signal(newEvent));

        while (true)
        {
            // Las suscripciones empiezan antes de leer el registro para no perder eventos.
            var isSubscribed = subscriptions.EnsureStarted();
            var snapshot = await cycle.RunAsync(DateTimeOffset.UtcNow, isSubscribed, cancellationToken);
            _snapshot = snapshot.ToJson();

            await Task.Delay(MinimumPause, cancellationToken);
            await newEvent.WaitAsync(interval - MinimumPause, cancellationToken);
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
            // Ya hay un ciclo pendiente, que también leerá este evento.
        }
    }
}
