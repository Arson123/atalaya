using Atalaya.Core;
using Atalaya.Windows;

namespace Atalaya.Tests;

public class MachineTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly AtalayaConfig Config = AtalayaConfig.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "atalaya.json")));

    [Theory]
    [InlineData("Microsoft Corporation", "Virtual Machine", true)]
    [InlineData("VMware, Inc.", "VMware20,1", true)]
    [InlineData("innotek GmbH", "VirtualBox", true)]
    [InlineData("QEMU", "Standard PC (Q35 + ICH9, 2009)", true)]
    [InlineData("Xen", "HVM domU", true)]
    [InlineData("Parallels Software International Inc.", "Parallels Virtual Platform", true)]
    [InlineData("Google", "Google Compute Engine", true)]
    [InlineData("Microsoft Corporation", "Surface Laptop 5", false)]
    [InlineData("Fabricante", "Modelo físico", false)]
    [InlineData("", "", null)]
    [InlineData(null, null, null)]
    public void VirtualMachine_IsDetectedByManufacturerAndModel(string? manufacturer, string? model, bool? expected) =>
        Assert.Equal(expected, WindowsMachine.IsVirtual(manufacturer, model));

    [Fact]
    public void Sensors_AreVisibleButDoNotAffectMachine()
    {
        var readings = SensorEvaluator.Evaluate(Now, "0.1.0");

        Assert.Equal(
            ["sensors.fans", "sensors.voltages", "sensors.board_temperature"], readings.Select(r => r.Metric));
        Assert.All(readings, r => Assert.Equal(UnknownReason.NoReader, r.Indicator!.Reason));
        Assert.Equal(
            new HealthSummary(HealthStatus.Unknown, Read: 0, Expected: 3, AffectsParent: false),
            Rollup.Component([.. readings.Select(r => r.Indicator!)]));
    }

    [Theory]
    [InlineData(0, HealthStatus.Ok)]
    [InlineData(1, HealthStatus.Warning)]
    [InlineData(2, HealthStatus.Critical)]
    [InlineData(5, HealthStatus.Unknown)]
    [InlineData(-1, HealthStatus.Unknown)]
    [InlineData(null, HealthStatus.Unknown)]
    public void WindowsDiskHealth_IsInterpreted(int? code, HealthStatus expected)
    {
        var reading = Assert.Single(
            WindowsDiskEvaluator.Evaluate([new("DISCO-PRUEBA", "MODELO", code, false)], Now, "0.1.0", Config));

        Assert.Equal("disk.windows_health", reading.Metric);
        Assert.Equal(expected, reading.Indicator!.Status);
    }

    [Fact]
    public void CA01_HealthyWindowsDisk_DoesNotHideSmartFailure()
    {
        var windows = WindowsDiskEvaluator.Evaluate([new("DISCO-PRUEBA", "MODELO", 0, false)], Now, "0.1.0", Config);
        var smart = new Indicator(HealthStatus.Unknown, UnknownReason.ReadFailed);

        Assert.Equal(HealthStatus.Unknown, Rollup.Component([windows[0].Indicator!, smart]).Status);
        Assert.Equal(
            UnknownReason.ReadFailed,
            Assert.Single(WindowsDiskEvaluator.Evaluate(null, Now, "0.1.0", Config)).Indicator!.Reason);
    }
}
