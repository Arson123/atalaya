using System.Text.Json.Nodes;
using Atalaya.Core;

namespace Atalaya.Tests;

public class ThresholdTests
{
    private static string DefaultJson => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "atalaya.json"));

    private static string Change(Action<JsonObject> change)
    {
        var json = JsonNode.Parse(DefaultJson)!.AsObject();
        change(json);
        return json.ToJsonString();
    }

    [Theory]
    [InlineData(ThresholdOperator.Above, 10, HealthStatus.Ok)]
    [InlineData(ThresholdOperator.Above, 11, HealthStatus.Warning)]
    [InlineData(ThresholdOperator.AtLeast, 10, HealthStatus.Warning)]
    [InlineData(ThresholdOperator.Below, 10, HealthStatus.Ok)]
    [InlineData(ThresholdOperator.Below, 9, HealthStatus.Warning)]
    [InlineData(ThresholdOperator.AtMost, 10, HealthStatus.Warning)]
    public void Evaluate_RespectsOperatorAtTheLimit(ThresholdOperator op, int value, HealthStatus expected) =>
        Assert.Equal(expected, ThresholdEvaluator.Evaluate(value, null, new Threshold(op, Warning: 10)).Status);

    [Fact]
    public void Evaluate_ReportsLimitAndSource()
    {
        var result = ThresholdEvaluator.Evaluate(45, null, new Threshold(ThresholdOperator.Below, 80, 50));

        Assert.Equal(
            new ThresholdResult(HealthStatus.Critical, 50, ThresholdOperator.Below, ThresholdSource.Configuration),
            result);
    }

    [Fact]
    public void Evaluate_ConfigurationCanBeStricterButNotLooserThanManufacturer()
    {
        var manufacturer = new Threshold(ThresholdOperator.AtLeast, Warning: 70, Critical: 80);
        var looser = new Threshold(ThresholdOperator.AtLeast, Warning: 90, Critical: 100);
        var stricter = new Threshold(ThresholdOperator.AtLeast, Warning: 50, Critical: 60);

        Assert.Equal(
            new ThresholdResult(HealthStatus.Critical, 80, ThresholdOperator.AtLeast, ThresholdSource.Manufacturer),
            ThresholdEvaluator.Evaluate(85, manufacturer, looser));
        Assert.Equal(
            new ThresholdResult(HealthStatus.Critical, 60, ThresholdOperator.AtLeast, ThresholdSource.Configuration),
            ThresholdEvaluator.Evaluate(65, manufacturer, stricter));
    }

    [Fact]
    public void Evaluate_WithoutThreshold_IsRejectedInsteadOfOk() =>
        Assert.Throws<ArgumentException>(() => ThresholdEvaluator.Evaluate(0, null, null));

    [Fact]
    public void DefaultConfig_ContainsApprovedValues()
    {
        var config = AtalayaConfig.Parse(DefaultJson);

        Assert.Equal(60, config.FastIntervalSeconds);
        Assert.Equal(1800, config.SmartIntervalSeconds);
        Assert.Equal(90, config.HistoryDays);
        Assert.Equal(30, config.AlertWindowDays);
        Assert.Equal(24, config.StandbyMaxAgeHours);
        Assert.Equal(3, config.UnknownAlertCycles);
        Assert.Equal(3, config.RecoveryCycles);
        Assert.Equal(90, config.MemoryTestValidDays);
        Assert.Equal(90, config.CrashWindowDays);
        Assert.Equal(new Threshold(ThresholdOperator.AtLeast, Warning: 2), config.ThresholdFor("memory.crashes"));
        Assert.Equal(new Threshold(ThresholdOperator.Below, 80, 50), config.ThresholdFor("battery.health_percent"));
        Assert.Equal(new Threshold(ThresholdOperator.AtLeast, Warning: 90), config.ThresholdFor("nvme.percentage_used"));
        Assert.Equal(new Threshold(ThresholdOperator.Above, Critical: 0), config.ThresholdFor("ata.187.growth"));
        Assert.Null(config.ThresholdFor("no.existe"));
    }

    [Fact]
    public void ModelThreshold_OverridesOnlyThatModelAndMetric()
    {
        var config = AtalayaConfig.Parse(Change(j => j["modelThresholds"] = JsonNode.Parse(
            """{ "MODELO-X": { "nvme.percentage_used": { "operator": ">=", "warning": 70 } } }""")));

        Assert.Equal(70, config.ThresholdFor("nvme.percentage_used", "MODELO-X")!.Warning);
        Assert.Equal(90, config.ThresholdFor("nvme.percentage_used", "OTRO")!.Warning);
        Assert.Equal(0, config.ThresholdFor("ata.5.raw", "MODELO-X")!.Warning);
    }

    [Fact]
    public void CpuTemperature_CanBeConfiguredOnlyForAModel()
    {
        var config = AtalayaConfig.Parse(Change(j => j["modelThresholds"] = JsonNode.Parse(
            """{ "CPU-X": { "cpu.temperature": { "operator": ">=", "warning": 85, "critical": 95 } } }""")));

        Assert.Equal(new Threshold(ThresholdOperator.AtLeast, 85, 95), config.ThresholdFor("cpu.temperature", "CPU-X"));
        Assert.Null(config.ThresholdFor("cpu.temperature", "OTRA"));
    }

    public static TheoryData<string> InvalidConfigs => new()
    {
        "",
        "null",
        "{}",
        Change(j => j["historyDay"] = 90),
        Change(j => j.Remove("historyDays")),
        Change(j => j["fastIntervalSeconds"] = 9),
        Change(j => j["fastIntervalSeconds"] = 61),
        Change(j => j["smartIntervalSeconds"] = 60),
        Change(j => j["unknownAlertCycles"] = 0),
        Change(j => j["recoveryCycles"] = 0),
        Change(j => j["historyDays"] = 10),
        Change(j => j["thresholds"] = new JsonObject()),
        Change(j => j["thresholds"]!.AsObject().Remove("ata.197.growth")),
        Change(j => j["thresholds"]!.AsObject().Remove("memory.crashes")),
        Change(j => j["thresholds"]!.AsObject().Remove("disk.windows_health")),
        Change(j => j["thresholds"]!.AsObject().Remove("gpu.ecc.dbe")),
        Change(j => j["thresholds"]!.AsObject().Remove("battery.health_percent")),
        Change(j => j["thresholds"]!.AsObject().Remove("network.crc.growth")),
        Change(j => j["expectedLinkMbps"] = new JsonObject { ["X"] = 0 }),
        Change(j => j["thresholds"]!.AsObject().Remove("whea.18.count")),
        Change(j => j["thresholds"]!["ata.5.raw"] = null),
        Change(j => j["thresholds"]!["ata.5.raw"] = JsonNode.Parse("""{ "operator": ">" }""")),
        Change(j => j["thresholds"]!["ata.5.raw"] = JsonNode.Parse("""{ "warning": 0 }""")),
        Change(j => j["thresholds"]!["ata.5.raw"] = JsonNode.Parse("""{ "operator": "=", "warning": 0 }""")),
        Change(j => j["thresholds"]!["ata.5.raw"] = JsonNode.Parse("""{ "operator": 0, "warning": 0 }""")),
        Change(j => j["thresholds"]!["battery.health_percent"] =
            JsonNode.Parse("""{ "operator": "<", "warning": 50, "critical": 80 }""")),
        Change(j => j["modelThresholds"] =
            JsonNode.Parse("""{ "X": { "no.existe": { "operator": ">", "warning": 0 } } }""")),
        Change(j => j["modelThresholds"] = JsonNode.Parse("""{ "X": null }""")),
        DefaultJson.Replace("\"historyDays\": 90,", "\"historyDays\": 90, \"historyDays\": 365,"),
    };

    [Theory]
    [MemberData(nameof(InvalidConfigs))]
    public void InvalidConfig_IsRejectedWithReason(string json)
    {
        var error = Assert.Throws<InvalidDataException>(() => AtalayaConfig.Parse(json));
        Assert.StartsWith("Configuración no válida: ", error.Message);
    }
}
