using System.Text;
using Atalaya.Core;
using Atalaya.Windows;

namespace Atalaya.Collector;

/// <summary>
/// Cada lector se ejecuta en su propio proceso: si una biblioteca o un controlador se bloquea, el resto sigue
/// funcionando.
/// </summary>
internal static class Plugins
{
    // Incluso si se bloquean varios lectores, dos ciclos completos tardan menos de 1 minuto (CA-05).
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(12);

    /// <summary>Ejecuta un lector en este proceso y escribe su resultado.</summary>
    public static int Run(string name)
    {
        var json = name switch
        {
            PluginNames.Machine => PluginOutput.ToJson(WindowsMachine.IsVirtual()),
            PluginNames.Memory => PluginOutput.ToJson(WindowsMemory.Read(baseline: null)),
            PluginNames.Network => PluginOutput.ToJson(WindowsNetwork.Read()),
            PluginNames.Battery => PluginOutput.ToJson(WindowsBattery.Read()),
            PluginNames.Gpu => PluginOutput.ToJson(ReadGpu()),
            PluginNames.Disks => PluginOutput.ToJson(WindowsDisk.Read()),
            PluginNames.Raid => PluginOutput.ToJson(WindowsRaid.Read()),
            _ => null,
        };
        if (json is null)
            return 2;

        // Se escriben los bytes directamente porque la consola podría usar otra codificación.
        using var output = Console.OpenStandardOutput();
        output.Write(Encoding.UTF8.GetBytes(json));
        return 0;
    }

    /// <summary>Ejecuta un lector en otro proceso. Devuelve null si falla o agota el tiempo.</summary>
    public static async Task<string?> RunIsolatedAsync(string name, CancellationToken cancellationToken)
    {
        var program = Environment.ProcessPath
            ?? throw new InvalidOperationException("No se conoce la ruta del programa.");
        var result = await ProcessRunner.RunAsync(
            program, ["--plugin", name], Timeout, cancellationToken: cancellationToken);
        return result is { ExitCode: 0 } ? result.Output : null;
    }

    private static GpuPluginResult ReadGpu()
    {
        var (nvidia, others) = WindowsGpu.Read();
        return new GpuPluginResult(nvidia, others);
    }
}
