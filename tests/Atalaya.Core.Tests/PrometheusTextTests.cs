using Atalaya.Core;

namespace Atalaya.Tests;

public class PrometheusTextTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private static ReadingContext Context(string component, string? id = "SERIE-SECRETA-123", string? model = "MODELO") =>
        new(component, id, model, "prueba", Now, "0.3.0");

    private static string Format(params Reading[] readings) =>
        PrometheusText.Format(MachineSnapshot.Create(readings, isVirtualMachine: false, Now, "0.3.0"));

    private static string[] Lines(string text) => text.Split('\n');

    [Fact]
    public void Statuses_UseTheRg01Codes_AndTheWorstPerMetric()
    {
        var text = Format(
            Reading.Reported(Context("disk", "A"), "ata.5.raw", HealthStatus.Warning, 1, null, "prueba"),
            Reading.Reported(Context("disk", "B"), "ata.5.raw", HealthStatus.Critical, 8, null, "prueba"),
            Reading.Reported(Context("cpu", "cpu"), "whea.18.count", HealthStatus.Ok, 0, null, "prueba"),
            Reading.Unknown(Context("memory", "memory"), "memory.test.failed", UnknownReason.ReadFailed));

        var lines = Lines(text);
        Assert.Contains("atalaya_reading_status{component=\"disk\",metric=\"ata.5.raw\"} 2", lines);
        Assert.Contains("atalaya_reading_status{component=\"cpu\",metric=\"whea.18.count\"} 0", lines);
        Assert.Contains("atalaya_reading_status{component=\"memory\",metric=\"memory.test.failed\"} 3", lines);
        Assert.Contains("atalaya_component_status{component=\"disk\"} 2", lines);
        Assert.Contains("atalaya_machine_status 2", lines);
        Assert.Contains("atalaya_last_update_timestamp_seconds 1782820800", lines);
        Assert.Contains("atalaya_info{version=\"0.3.0\"} 1", lines);
        Assert.Contains("# TYPE atalaya_reading_status gauge", lines);
        Assert.Single(lines, l => l.StartsWith("atalaya_reading_status{component=\"disk\"", StringComparison.Ordinal));
        Assert.EndsWith("\n", text);
    }

    [Fact]
    public void Coverage_IsExported()
    {
        var snapshot = MachineSnapshot.Create(
            [Reading.Reported(Context("cpu", "cpu"), "whea.18.count", HealthStatus.Ok, 0, null, "prueba")],
            isVirtualMachine: false, Now, "0.3.0");

        var lines = Lines(PrometheusText.Format(snapshot));

        Assert.Contains($"atalaya_coverage_read {snapshot.Read}", lines);
        Assert.Contains($"atalaya_coverage_expected {snapshot.Expected}", lines);
    }

    [Fact]
    public void HardwareIdsAndModels_NeverLeaveTheMachine()
    {
        var text = Format(Reading.Reported(Context("disk"), "ata.5.raw", HealthStatus.Critical, 8, null, "prueba"));

        Assert.DoesNotContain("SERIE-SECRETA", text);
        Assert.DoesNotContain("MODELO", text);
    }

    [Fact]
    public void KnownLimitationsAndInformation_AreNotExported()
    {
        var text = Format(
            Reading.Unknown(Context("cpu", "cpu"), "cpu.temperature", UnknownReason.NotSupported),
            Reading.Unknown(Context("sensors", "sensors"), "sensors.fans", UnknownReason.NoReader),
            Reading.Information(Context("cpu", "cpu"), "whea.17.count", 2, "eventos"));

        Assert.DoesNotContain("cpu.temperature", text);
        Assert.DoesNotContain("sensors.fans", text);
        Assert.DoesNotContain("whea.17.count", text);
    }

    [Fact]
    public void LabelValues_AreEscaped()
    {
        var text = Format(Reading.Reported(
            Context("sensors", "s"), "bmc.sensor.Temp \"CPU\" \\ 1\nlínea", HealthStatus.Warning, 1, null, "prueba"));

        Assert.Contains(
            "atalaya_reading_status{component=\"sensors\",metric=\"bmc.sensor.Temp \\\"CPU\\\" \\\\ 1\\nlínea\"} 1",
            Lines(text));
    }
}
