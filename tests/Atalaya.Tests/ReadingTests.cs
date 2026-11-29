using System.Text.Json;
using Atalaya.Core;

namespace Atalaya.Tests;

public sealed class ReadingTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly ReadingContext Context =
        new("disk", "ID-PRUEBA", "MODELO-PRUEBA", "smartctl", Now, "0.1.0");

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private static Reading Pending(decimal value) => Reading.Measured(
        Context, "ata.197.raw", value, "sectores", null, new Threshold(ThresholdOperator.Above, Warning: 0));

    [Fact]
    public void Measured_ExplainsMetricValueLimitAndSource()
    {
        var reading = Pending(3);

        Assert.Equal(HealthStatus.Warning, reading.Indicator!.Status);
        Assert.Equal("ata.197.raw = 3 sectores; límite: > 0 (configuración); fuente: smartctl", reading.Explanation);
    }

    [Fact]
    public void Measured_Ok_KeepsThresholdButNeedsNoExplanation()
    {
        var reading = Pending(0);

        Assert.Equal(HealthStatus.Ok, reading.Indicator!.Status);
        Assert.Equal(new Threshold(ThresholdOperator.Above, Warning: 0), reading.ConfiguredThreshold);
        Assert.Null(reading.Explanation);
    }

    [Fact]
    public void Unknown_HasNoValueAndExplainsReason()
    {
        var reading = Reading.Unknown(Context, "ata.197.raw", UnknownReason.ReadFailed);

        Assert.Equal(HealthStatus.Unknown, reading.Indicator!.Status);
        Assert.Null(reading.Value);
        Assert.Equal("ata.197.raw: no se pudo leer; fuente: smartctl", reading.Explanation);
    }

    [Fact]
    public void EveryUnknownReason_HasAnExplanation() =>
        Assert.All(Enum.GetValues<UnknownReason>(), reason =>
            Assert.False(string.IsNullOrWhiteSpace(Reading.Unknown(Context, "m", reason).Explanation)));

    [Fact]
    public void JsonLog_WritesOneCompleteObjectPerLine()
    {
        JsonLog.Append(_directory, Pending(3));
        JsonLog.Append(_directory, Reading.Unknown(Context, "ata.198.raw", UnknownReason.ReadFailed));

        var lines = File.ReadAllLines(Path.Combine(_directory, "atalaya-20261129.jsonl"));
        Assert.Equal(2, lines.Length);

        using var first = JsonDocument.Parse(lines[0]);
        var root = first.RootElement;
        var context = root.GetProperty("context");
        Assert.Equal("disk", context.GetProperty("component").GetString());
        Assert.Equal("ID-PRUEBA", context.GetProperty("stableId").GetString());
        Assert.Equal("smartctl", context.GetProperty("dataSource").GetString());
        Assert.Equal("0.1.0", context.GetProperty("collectorVersion").GetString());
        Assert.Equal(Now, context.GetProperty("timestamp").GetDateTimeOffset());
        Assert.Equal("ata.197.raw", root.GetProperty("metric").GetString());
        Assert.Equal(3, root.GetProperty("value").GetDecimal());
        Assert.Equal("sectores", root.GetProperty("unit").GetString());
        Assert.Equal(">", root.GetProperty("configuredThreshold").GetProperty("operator").GetString());
        Assert.Equal("Warning", root.GetProperty("indicator").GetProperty("status").GetString());
        Assert.Contains("límite", lines[0]);

        using var second = JsonDocument.Parse(lines[1]);
        Assert.Equal(JsonValueKind.Null, second.RootElement.GetProperty("value").ValueKind);
        Assert.Equal("ReadFailed", second.RootElement.GetProperty("indicator").GetProperty("reason").GetString());
    }

    [Fact]
    public void JsonLog_DeletesOnlyItsOldFiles()
    {
        Directory.CreateDirectory(_directory);
        string[] names = ["atalaya-20260830.jsonl", "atalaya-20260831.jsonl", "atalaya-otro.jsonl", "notas.txt"];
        foreach (var name in names)
            File.WriteAllText(Path.Combine(_directory, name), "");

        JsonLog.DeleteBefore(_directory, Now.AddDays(-90));

        Assert.Equal(
            ["atalaya-20260831.jsonl", "atalaya-otro.jsonl", "notas.txt"],
            Directory.GetFiles(_directory).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }
}
