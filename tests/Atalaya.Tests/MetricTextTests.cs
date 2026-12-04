using System.Text.RegularExpressions;
using Atalaya.App;

namespace Atalaya.Tests;

/// <summary>Títulos claros de cada dato, para que la app no muestre nombres técnicos a cualquier persona.</summary>
public class MetricTextTests
{
    // Claves de ajustes del historial, no datos que se muestren.
    private static readonly HashSet<string> Settings =
    [
        "smart.last_report", "linux.edac", "linux.edac.known", "linux.sensors", "linux.throttling",
        "rasdaemon.confirmed",
        // Nombres de pruebas activas, no métricas.
        "smart.short", "smart.long", "memory.offline", "gpu.dcgm.",
    ];

    [Theory]
    [InlineData("memory.crashes", "Pantallazos recientes")]
    [InlineData("ata.197.raw", "Sectores pendientes de reasignar")]
    [InlineData("nvme.percentage_used", "Desgaste estimado")]
    public void Title_IsPlainForKnownMetrics(string metric, string title) => Assert.Equal(title, MetricText.Title(metric));

    [Theory]
    [InlineData("bmc.drive.Disk 0", "Estado del disco según el BMC: Disk 0")]
    [InlineData("sensors.temperature.nct6798.cputin", "Temperatura: cputin")]
    [InlineData("cpu.temperature.Tctl", "Temperatura de la CPU: Tctl")]
    [InlineData("memory.ue.mc0 DIMM_A1", "Errores de RAM no corregidos: mc0 DIMM_A1")]
    public void Title_UsesPrefixRulesForDynamicMetrics(string metric, string title) =>
        Assert.Equal(title, MetricText.Title(metric));

    [Theory]
    [InlineData("foo.bar")]
    [InlineData("ata.9.raw")]
    public void UnknownMetrics_KeepTheirTechnicalName(string metric) => Assert.Equal(metric, MetricText.Title(metric));

    [Fact]
    public void EveryMetricInTheCode_HasAPlainTitle()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Atalaya.slnx")))
            root = root.Parent;
        Assert.NotNull(root);

        var pattern = new Regex(
            "\"((?:ata|nvme|disk|smart|cpu|memory|whea|gpu|network|battery|sensors|raid|bmc|machine|linux|rasdaemon|events)\\.[a-z0-9_.]+)\"");
        var metrics = Directory.EnumerateFiles(Path.Combine(root.FullName, "src", "Atalaya.Core"), "*.cs", SearchOption.AllDirectories)
            .SelectMany(file => pattern.Matches(File.ReadAllText(file)).Select(m => m.Groups[1].Value))
            .Where(m => !Settings.Contains(m))
            .ToHashSet();

        Assert.True(metrics.Count > 80, $"Solo se encontraron {metrics.Count} métricas.");
        Assert.Empty(metrics.Where(m => MetricText.Title(m) == m).Order());
    }
}
