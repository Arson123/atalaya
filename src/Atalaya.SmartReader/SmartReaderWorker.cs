using System.Diagnostics;
using Atalaya.Core;
using Atalaya.Windows;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Atalaya.SmartReader;

/// <summary>
/// Es la única parte que necesita permisos de administrador. Solo ejecuta smartctl con argumentos fijos y guarda el
/// resultado; no usa la red ni recibe órdenes.
/// </summary>
internal sealed class SmartReaderWorker(ILogger<SmartReaderWorker> logger) : BackgroundService
{
    private static readonly TimeSpan TimeoutPerDevice = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Libera el hilo para que Windows no espere a que termine la primera lectura.
            await Task.Yield();
            // Empieza antes de ejecutar smartctl, para incluir su consumo.
            using var usage = ResourceUsage.TryStart();
            if (usage is null)
                logger.LogWarning("No se puede medir el consumo. La vigilancia continúa.");

            var config = AtalayaConfig.Parse(await File.ReadAllTextAsync(AtalayaPaths.Config, stoppingToken));
            while (true)
            {
                // Se usa la hora de inicio para que los datos no parezcan más recientes de lo que son.
                var time = DateTimeOffset.UtcNow;
                var results = await ReadAsync(stoppingToken);
                SmartReport.Write(
                    AtalayaPaths.SmartReport, new SmartReport(time, results, usage?.Read(AtalayaInfo.Version)));
                var clock = Stopwatch.StartNew();
                await ReaderPause.WaitAsync(
                    TimeSpan.FromSeconds(config.SmartIntervalSeconds), () => DateTimeOffset.UtcNow, () => clock.Elapsed,
                    Task.Delay, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Windows pidió detener el servicio.
        }
        catch (Exception e)
        {
            logger.LogCritical(e, "El lector SMART se detuvo por un error: {Message}", e.Message);
            // Windows solo reinicia el servicio si termina con un código de error.
            Environment.Exit(1);
        }
    }

    private async Task<IReadOnlyList<SmartctlResult>?> ReadAsync(CancellationToken cancellationToken)
    {
        // Si un usuario normal pudiera reemplazar smartctl, conseguiría permisos de administrador.
        if (!FileProtection.IsProtected(AtalayaPaths.Smartctl))
        {
            logger.LogError("No se ejecutó smartctl: falta, no está protegido o no se pudo comprobar.");
            return null;
        }

        return await SmartctlRunner.ReadAllAsync(AtalayaPaths.Smartctl, TimeoutPerDevice, cancellationToken);
    }
}
