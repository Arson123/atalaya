using System.Text;
using Atalaya.Core;
using Atalaya.Linux;

namespace Atalaya.Service.Linux;

/// <summary>
/// Cada lector se ejecuta en su propio proceso: si uno se bloquea, el resto sigue funcionando. Los datos que necesitan
/// permisos los deja el lector separado en su informe.
/// </summary>
internal static class Plugins
{
    // Incluso si se bloquean varios lectores, dos ciclos completos tardan menos de 1 minuto (CA-05).
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(12);

    public static int Run(string name)
    {
        var json = name switch
        {
            PluginNames.Machine => PluginOutput.ToJson(LinuxComponents.IsVirtual()),
            PluginNames.Sensors => PluginOutput.ToJson(LinuxSensors.Read()),
            PluginNames.Throttling => PluginOutput.ToJson(LinuxThrottling.Read()),
            PluginNames.Edac => PluginOutput.ToJson(LinuxMemory.ReadEdac()),
            PluginNames.Network => PluginOutput.ToJson(LinuxComponents.ReadNetwork()),
            PluginNames.Battery => PluginOutput.ToJson(LinuxComponents.ReadBatteries()),
            PluginNames.Gpu => PluginOutput.ToJson(LinuxComponents.ReadGpus()),
            PluginNames.Disks => PluginOutput.ToJson(LinuxComponents.ReadDisks()),
            PluginNames.Raid => PluginOutput.ToJson(LinuxComponents.ReadRaid()),
            _ => null,
        };
        if (json is null)
            return 2;

        using var output = Console.OpenStandardOutput();
        output.Write(Encoding.UTF8.GetBytes(json));
        return 0;
    }

    public static async Task<string?> RunIsolatedAsync(
        string name, AtalayaConfig config, CancellationToken cancellationToken)
    {
        if (name is PluginNames.Smbios or PluginNames.Rasdaemon)
        {
            // El lector escribe su informe en cada ciclo: si no es reciente, sus datos salen en Unknown.
            var maxAge = TimeSpan.FromSeconds(2 * config.FastIntervalSeconds) + TimeSpan.FromMinutes(1);
            return ReaderReportFile.PluginJson(
                name, ReaderReportFile.Read(LinuxPaths.ReaderReport, DateTimeOffset.UtcNow, maxAge));
        }

        var result = await ProcessRunner.RunAsync(
            Environment.ProcessPath!, ["--plugin", name], Timeout, cancellationToken: cancellationToken);
        return result is { ExitCode: 0 } ? result.Output : null;
    }
}
