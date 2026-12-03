using System.Text;
using Atalaya.Core;
using Atalaya.Core.Central;
using Atalaya.Windows;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Atalaya.Collector;

/// <summary>Servicio AtalayaUplink: envía el estado a la consola central. Es el único con su token.</summary>
internal sealed class UplinkWorker(ILogger<UplinkWorker> logger, IHostApplicationLifetime lifetime) : BackgroundService
{
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Yield();
            await UplinkService.RunAsync(
                () => AtalayaConfig.Parse(File.ReadAllText(AtalayaPaths.Config)),
                () => WindowsSecret.Load(AtalayaPaths.ConsoleSecret, AdminCommands.ConsolePurpose) is { } token
                    ? Encoding.UTF8.GetString(token)
                    : null,
                async token => SnapshotPipe.FindServiceSid() is { } owner
                    ? await SnapshotPipe.ReadAsync(SnapshotPipe.DefaultName, owner, ReadTimeout, token)
                    : null,
                message => logger.LogWarning("{Message}", message),
                stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            logger.LogError("El servicio de envío a la consola se detuvo por un error: {Message}", e.Message);
            Environment.ExitCode = 1;
            lifetime.StopApplication();
        }
    }
}
