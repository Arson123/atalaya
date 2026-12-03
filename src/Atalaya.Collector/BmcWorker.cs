using Atalaya.Core;
using Atalaya.Core.Redfish;
using Atalaya.Windows;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Atalaya.Collector;

/// <summary>Servicio AtalayaBmc: el único con red y con la credencial del BMC.</summary>
internal sealed class BmcWorker(ILogger<BmcWorker> logger, IHostApplicationLifetime lifetime) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Yield();
            await BmcService.RunAsync(
                () => AtalayaConfig.Parse(File.ReadAllText(AtalayaPaths.Config)),
                () => WindowsBmcSecret.Load(AtalayaPaths.BmcSecret),
                AtalayaPaths.BmcReport,
                stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            // Windows lo reinicia según su política de recuperación. El mensaje nunca incluye la credencial.
            logger.LogError("El servicio del BMC se detuvo por un error: {Message}", e.Message);
            Environment.ExitCode = 1;
            lifetime.StopApplication();
        }
    }
}
