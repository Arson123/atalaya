using System.Text.Json.Nodes;
using Atalaya.Core;

namespace Atalaya.Tests;

public sealed class SmartctlEvaluatorTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    private static readonly AtalayaConfig Config = AtalayaConfig.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "atalaya.json")));

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}.db");
    private readonly HistoryStore _history;

    public SmartctlEvaluatorTests() => _history = new HistoryStore(_path);

    public void Dispose()
    {
        _history.Dispose();
        File.Delete(_path);
    }

    // Datos inventados con la estructura de smartctl 7.5.
    private static JsonObject Ata(params (int Id, string Name, long Raw)[] attributes) => new()
    {
        ["smartctl"] = new JsonObject { ["exit_status"] = 0 },
        ["device"] = new JsonObject { ["name"] = "/dev/sda", ["protocol"] = "ATA" },
        ["model_name"] = "DISCO-PRUEBA",
        ["serial_number"] = "SERIE-PRUEBA",
        ["smart_status"] = new JsonObject { ["passed"] = true },
        ["temperature"] = new JsonObject { ["current"] = 35 },
        ["ata_smart_attributes"] = new JsonObject
        {
            ["table"] = new JsonArray([.. attributes.Select(a => Attribute(a.Id, a.Name, a.Raw, $"{a.Raw}"))]),
        },
        ["ata_smart_self_test_log"] = new JsonObject
        {
            ["standard"] = new JsonObject { ["revision"] = 1, ["count"] = 0 },
        },
    };

    private static JsonObject Attribute(int id, string name, long raw, string text) => new()
    {
        ["id"] = id,
        ["name"] = name,
        ["raw"] = new JsonObject { ["value"] = raw, ["string"] = text },
    };

    private static JsonObject Nvme() => new()
    {
        ["smartctl"] = new JsonObject { ["exit_status"] = 0 },
        ["device"] = new JsonObject { ["name"] = "/dev/nvme0", ["protocol"] = "NVMe" },
        ["model_name"] = "NVME-PRUEBA",
        ["serial_number"] = "SERIE-NVME",
        ["smart_status"] = new JsonObject { ["passed"] = true },
        ["temperature"] = new JsonObject { ["current"] = 40 },
        ["nvme_smart_health_information_log"] = new JsonObject
        {
            ["critical_warning"] = 0,
            ["available_spare"] = 100,
            ["available_spare_threshold"] = 10,
            ["percentage_used"] = 3,
            ["media_errors"] = 0,
            ["unsafe_shutdowns"] = 7,
            ["num_err_log_entries"] = 2,
        },
        ["nvme_self_test_log"] = new JsonObject { ["table"] = new JsonArray() },
    };

    private static JsonObject Health(JsonObject nvme) => nvme["nvme_smart_health_information_log"]!.AsObject();

    private Dictionary<string, Reading> Evaluate(JsonNode json, double hours = 0) =>
        Evaluate(json.ToJsonString(), hours);

    private Dictionary<string, Reading> Evaluate(string json, double hours = 0) =>
        SmartctlEvaluator.Evaluate(json, Now.AddHours(hours), "0.1.0", Config, _history)
            .ToDictionary(r => r.Metric);

    private static void AssertUnknown(UnknownReason reason, Reading reading) =>
        Assert.Equal(new Indicator(HealthStatus.Unknown, reason), reading.Indicator);

    [Theory]
    [InlineData("")]
    [InlineData("esto no es JSON")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{ "device": "texto" }""")]
    [InlineData("""{ "device": { "protocol": "SCSI" } }""")]
    public void CA01_UnusableOutput_IsUnknown(string json) =>
        AssertUnknown(UnknownReason.ReadFailed, Assert.Single(Evaluate(json)).Value);

    [Fact]
    public void CA01_MissingSections_AreUnknownNotZero()
    {
        var json = Ata();
        json.Remove("smart_status");
        json.Remove("ata_smart_attributes");
        json.Remove("ata_smart_self_test_log");

        var readings = Evaluate(json);

        foreach (var metric in new[]
        {
            "smart.failed", "ata.selftest.failed", "ata.5.raw", "ata.187.growth", "ata.188.growth",
            "ata.197.raw", "ata.197.growth", "ata.198.growth", "ata.199.growth",
        })
        {
            AssertUnknown(UnknownReason.ReadFailed, readings[metric]);
        }
    }

    [Fact]
    public void PartialResultWithExitCode4_KeepsValidData()
    {
        var json = Ata((5, "Reallocated_Sector_Ct", 0));
        json["smartctl"]!["exit_status"] = 4;
        json.Remove("ata_smart_self_test_log");

        var readings = Evaluate(json);

        Assert.Equal(HealthStatus.Ok, readings["ata.5.raw"].Indicator!.Status);
        AssertUnknown(UnknownReason.ReadFailed, readings["ata.selftest.failed"]);
    }

    [Fact]
    public void CA02_PendingSectorWithPassedStatus_IsWarning()
    {
        var readings = Evaluate(Ata((197, "Current_Pending_Sector", 1)));

        Assert.Equal(HealthStatus.Ok, readings["smart.failed"].Indicator!.Status);
        Assert.Equal(HealthStatus.Warning, readings["ata.197.raw"].Indicator!.Status);
        Assert.Equal(
            HealthStatus.Warning,
            Rollup.Component([.. readings.Values.Select(r => r.Indicator).OfType<Indicator>()]).Status);
    }

    [Theory]
    [InlineData(187, "Reported_Uncorrect", HealthStatus.Critical)]
    [InlineData(188, "Command_Timeout", HealthStatus.Warning)]
    [InlineData(197, "Current_Pending_Sector", HealthStatus.Critical)]
    [InlineData(198, "Offline_Uncorrectable", HealthStatus.Critical)]
    [InlineData(199, "UDMA_CRC_Error_Count", HealthStatus.Warning)]
    public void CA03_Growth_HasExpectedSeverityAndNotifiesOnce(int id, string name, HealthStatus expected)
    {
        var metric = $"ata.{id}.growth";
        var first = Evaluate(Ata((id, name, 5)))[metric];
        var second = Evaluate(Ata((id, name, 6)), hours: 1)[metric];
        var third = Evaluate(Ata((id, name, 6)), hours: 2)[metric];

        AssertUnknown(UnknownReason.AwaitingSecondReading, first);
        Assert.Equal(1, second.Value);
        Assert.Equal(expected, second.Indicator!.Status);
        Assert.Equal(expected, third.Indicator!.Status);
        Assert.StartsWith($"{metric} = 1;", second.Explanation);

        var (state, notify) = AlertRules.Next(AlertState.Initial, second.Indicator, 3, 3);
        Assert.Equal(expected, notify);
        Assert.Null(AlertRules.Next(state, third.Indicator, 3, 3).Notify);
    }

    [Fact]
    public void StableNonZeroCrcCounter_IsOkAndGrowthPointsToCable()
    {
        Evaluate(Ata((199, "UDMA_CRC_Error_Count", 5)));

        Assert.Equal(
            HealthStatus.Ok, Evaluate(Ata((199, "UDMA_CRC_Error_Count", 5)), 1)["ata.199.growth"].Indicator!.Status);
        Assert.Contains("cable", Evaluate(Ata((199, "UDMA_CRC_Error_Count", 6)), 2)["ata.199.growth"].Explanation);
    }

    [Fact]
    public void FailedSelfAssessment_IsCritical()
    {
        var json = Ata();
        json["smart_status"]!["passed"] = false;

        Assert.Equal(HealthStatus.Critical, Evaluate(json)["smart.failed"].Indicator!.Status);
    }

    [Fact]
    public void AttributeNeverOffered_IsNotSupported_ButLostAttributeIsReadFailure()
    {
        var without197 = Ata((9, "Power_On_Hours", 1));
        AssertUnknown(UnknownReason.NotSupported, Evaluate(without197)["ata.197.raw"]);

        Evaluate(Ata((197, "Current_Pending_Sector", 0)), 1);

        var lost = Evaluate(without197, 2);
        AssertUnknown(UnknownReason.ReadFailed, lost["ata.197.raw"]);
        AssertUnknown(UnknownReason.ReadFailed, lost["ata.197.growth"]);
    }

    [Fact]
    public void EmptyAttributeTable_IsReadFailureNotUnsupported() =>
        AssertUnknown(UnknownReason.ReadFailed, Evaluate(Ata())["ata.197.raw"]);

    [Theory]
    [InlineData("Unknown_Attribute", 0, "0")]
    [InlineData("Otro_Significado", 0, "0")]
    [InlineData("Current_Pending_Sector", 4_295_032_833, "1 1 1")]
    [InlineData("Current_Pending_Sector", -1, "-1")]
    public void UncertainAttribute_IsUnknownAndNotStored(string name, long raw, string text)
    {
        var json = Ata();
        json["ata_smart_attributes"]!["table"]!.AsArray().Add(Attribute(197, name, raw, text));

        var readings = Evaluate(json);

        AssertUnknown(UnknownReason.ReadFailed, readings["ata.197.raw"]);
        AssertUnknown(UnknownReason.ReadFailed, readings["ata.197.growth"]);
        Assert.Empty(_history.Read(readings["ata.197.raw"].Context.StableId!, "ata.197.raw"));
    }

    // raw = alto * 2^32 + medio * 2^16 + bajo
    [Theory]
    [InlineData(5, "Reallocated_Sector_Ct", 0x0000_0000_0003, "3", 3)]
    [InlineData(5, "Reallocated_Sector_Ct", 0x0007_0009_0003, "3 (7 9)", 3)]
    [InlineData(188, "Command_Timeout", 0x0001_0002_0003, "1 2 3", 6)]
    [InlineData(188, "Command_Timeout", 0x0000_0000_0005, "0 0 5", 5)]
    [InlineData(188, "Command_Timeouts", 0x0000_0000_0005, "5", 5)]
    public void CombinedCounters_AreDecodedWhenTextAndNumberMatch(
        int id, string name, long raw, string text, int expected)
    {
        var json = Ata((9, "Power_On_Hours", 1));
        json["ata_smart_attributes"]!["table"]!.AsArray().Add(Attribute(id, name, raw, text));

        Assert.Equal(expected, Evaluate(json)[$"ata.{id}.raw"].Value);
    }

    [Theory]
    [InlineData(5, "Reallocated_Sector_Ct", 0x0007_0009_0003, "3 (9 7)")]
    [InlineData(5, "Reallocated_Sector_Ct", 0x0001_0002_0003, "1 2 3")]
    [InlineData(188, "Command_Timeout", 0x0001_0002_0003, "3 2 1")]
    [InlineData(188, "Command_Timeout", 0x0007_0009_0003, "3 (7 9)")]
    [InlineData(188, "Command_Timeout", 0x1_0000_0000_0005, "0 0 5")]
    [InlineData(197, "Current_Pending_Sector", 0x0001_0002_0003, "1 2 3")]
    public void CombinedCounters_ThatDoNotMatch_AreUnknownAndNotStored(int id, string name, long raw, string text)
    {
        var json = Ata((9, "Power_On_Hours", 1));
        json["ata_smart_attributes"]!["table"]!.AsArray().Add(Attribute(id, name, raw, text));

        var readings = Evaluate(json);

        var metric = id == 188 ? "ata.188.growth" : $"ata.{id}.raw";
        AssertUnknown(UnknownReason.ReadFailed, readings[metric]);
        Assert.Empty(_history.Read(readings[metric].Context.StableId!, $"ata.{id}.raw"));
    }

    [Fact]
    public void CombinedCommandTimeouts_WarnWhenAnyCounterGrows()
    {
        Reading Growth(long raw, string text, double hours)
        {
            var json = Ata((9, "Power_On_Hours", 1));
            json["ata_smart_attributes"]!["table"]!.AsArray().Add(Attribute(188, "Command_Timeout", raw, text));
            return Evaluate(json, hours)["ata.188.growth"];
        }

        Growth(0x0001_0002_0003, "1 2 3", 0);
        Assert.Equal(HealthStatus.Ok, Growth(0x0001_0002_0003, "1 2 3", 1).Indicator!.Status);
        Assert.Equal(HealthStatus.Warning, Growth(0x0002_0002_0003, "2 2 3", 2).Indicator!.Status);
    }

    [Fact]
    public void AttributeMarkedAsNotInUse_IsNotSupported_UnlessItWasReadBefore()
    {
        var notInUse = Ata((197, "Not_In_Use", 0));
        AssertUnknown(UnknownReason.NotSupported, Evaluate(notInUse)["ata.197.raw"]);

        Evaluate(Ata((197, "Current_Pending_Sector", 0)), 1);

        AssertUnknown(UnknownReason.ReadFailed, Evaluate(notInUse, 2)["ata.197.raw"]);
    }

    [Fact]
    public void WithoutStableId_GrowthIsUnknownButCurrentValueIsEvaluated()
    {
        var json = Ata((197, "Current_Pending_Sector", 2));
        json.Remove("serial_number");

        var readings = Evaluate(json);

        Assert.Null(readings["ata.197.raw"].Context.StableId);
        Assert.Equal(HealthStatus.Warning, readings["ata.197.raw"].Indicator!.Status);
        AssertUnknown(UnknownReason.ReadFailed, readings["ata.197.growth"]);
    }

    [Fact]
    public void CA10_StableId_DoesNotDependOnDevicePath()
    {
        var moved = Ata();
        moved["device"]!["name"] = "/dev/sdb";

        Assert.Equal(
            Evaluate(Ata())["smart.failed"].Context.StableId, Evaluate(moved)["smart.failed"].Context.StableId);
    }

    [Theory]
    [InlineData(-41, false)]
    [InlineData(-40, true)]
    [InlineData(150, true)]
    [InlineData(151, false)]
    public void Temperature_IsInformationalAndImpossibleValuesAreUnknown(int value, bool valid)
    {
        var json = Ata();
        json["temperature"]!["current"] = value;

        var reading = Evaluate(json)["disk.temperature"];

        if (valid)
        {
            Assert.Equal(value, reading.Value);
            Assert.Null(reading.Indicator);
        }
        else
        {
            Assert.Null(reading.Value);
            AssertUnknown(UnknownReason.ReadFailed, reading);
        }
    }

    [Fact]
    public void AtaSelfTest_UsesLatestConclusiveResult()
    {
        static JsonObject Result(bool? passed) => new()
        {
            ["status"] = passed is { } p ? new JsonObject { ["passed"] = p } : new JsonObject { ["value"] = 16 },
        };

        HealthStatus Latest(params bool?[] results)
        {
            var json = Ata();
            json["ata_smart_self_test_log"]!["standard"] = new JsonObject
            {
                ["count"] = results.Length,
                ["table"] = new JsonArray([.. results.Select(Result)]),
            };
            return Evaluate(json)["ata.selftest.failed"].Indicator!.Status;
        }

        Assert.Equal(HealthStatus.Critical, Latest(null, false, true));
        Assert.Equal(HealthStatus.Ok, Latest(true, false));
        Assert.Equal(HealthStatus.Ok, Latest());
    }

    [Fact]
    public void AtaSelfTest_CountWithoutTable_IsUnknown()
    {
        var json = Ata();
        json["ata_smart_self_test_log"]!["standard"]!["count"] = 1;

        AssertUnknown(UnknownReason.ReadFailed, Evaluate(json)["ata.selftest.failed"]);
    }

    [Fact]
    public void Nvme_HealthyDisk_ReadsEveryRequiredField()
    {
        Evaluate(Nvme());
        var readings = Evaluate(Nvme(), 1);

        foreach (var metric in new[]
        {
            "smart.failed", "nvme.critical_warning", "nvme.available_spare", "nvme.percentage_used",
            "nvme.media_errors.growth", "nvme.selftest.failed",
        })
        {
            Assert.Equal(HealthStatus.Ok, readings[metric].Indicator!.Status);
        }

        Assert.Equal(7, readings["nvme.unsafe_shutdowns"].Value);
        Assert.Equal(2, readings["nvme.error_log_entries"].Value);
        Assert.Equal(40, readings["disk.temperature"].Value);
    }

    [Fact]
    public void CA04_NvmeCriticalWarning_IsCriticalAndExplainsEveryBit()
    {
        var json = Nvme();
        Health(json)["critical_warning"] = 0b1000_1001;

        var reading = Evaluate(json)["nvme.critical_warning"];

        Assert.Equal(HealthStatus.Critical, reading.Indicator!.Status);
        Assert.Contains("reserva por debajo del umbral", reading.Explanation);
        Assert.Contains("solo lectura", reading.Explanation);
        Assert.Contains("bit 7 desconocido", reading.Explanation);
    }

    [Theory]
    [InlineData(11, HealthStatus.Ok)]
    [InlineData(10, HealthStatus.Critical)]
    public void CA04_NvmeSpare_UsesManufacturerThreshold(int spare, HealthStatus expected)
    {
        var json = Nvme();
        Health(json)["available_spare"] = spare;

        var reading = Evaluate(json)["nvme.available_spare"];

        Assert.Equal(expected, reading.Indicator!.Status);
        Assert.Equal(new Threshold(ThresholdOperator.AtMost, Critical: 10), reading.ManufacturerThreshold);
    }

    [Theory]
    [InlineData(89, HealthStatus.Ok)]
    [InlineData(90, HealthStatus.Warning)]
    [InlineData(130, HealthStatus.Warning)]
    public void NvmeWear_IsPlanningWarningEvenAbove100(int used, HealthStatus expected)
    {
        var json = Nvme();
        Health(json)["percentage_used"] = used;

        Assert.Equal(expected, Evaluate(json)["nvme.percentage_used"].Indicator!.Status);
    }

    [Fact]
    public void NvmeMediaErrorsGrowth_IsCritical()
    {
        Evaluate(Nvme());
        var json = Nvme();
        Health(json)["media_errors"] = 1;

        Assert.Equal(HealthStatus.Critical, Evaluate(json, 1)["nvme.media_errors.growth"].Indicator!.Status);
    }

    [Fact]
    public void NvmeMissingOrInvalidFields_AreUnknownNotZero()
    {
        var json = Nvme();
        Health(json).Remove("critical_warning");
        Health(json).Remove("available_spare_threshold");
        Health(json)["percentage_used"] = -1;
        Health(json)["media_errors"] = "texto";
        json.Remove("nvme_self_test_log");

        var readings = Evaluate(json);

        foreach (var metric in new[]
        {
            "nvme.critical_warning", "nvme.available_spare", "nvme.percentage_used",
            "nvme.media_errors.growth", "nvme.selftest.failed",
        })
        {
            AssertUnknown(UnknownReason.ReadFailed, readings[metric]);
        }
    }

    [Theory]
    [InlineData(0, HealthStatus.Ok)]
    [InlineData(1, HealthStatus.Ok)]
    [InlineData(5, HealthStatus.Critical)]
    [InlineData(7, HealthStatus.Critical)]
    public void NvmeSelfTest_DistinguishesFailureFromCancellation(int result, HealthStatus expected)
    {
        var json = Nvme();
        json["nvme_self_test_log"]!["table"] = new JsonArray(
            new JsonObject { ["self_test_result"] = new JsonObject { ["value"] = result } });

        Assert.Equal(expected, Evaluate(json)["nvme.selftest.failed"].Indicator!.Status);
    }

    [Fact]
    public void Firmware_IsKeptInTheContext_AndInTheSnapshotOnlyWhenKnown()
    {
        var json = Ata((5, "Reallocated_Sector_Ct", 0));
        json["firmware_version"] = "FW-1.2";

        var reading = Evaluate(json).Values.First();
        Assert.Equal("FW-1.2", reading.Context.Firmware);

        var snapshot = MachineSnapshot.Create([reading], isVirtualMachine: false, Now, "0.3.0").ToJson();
        Assert.Contains("\"firmware\":\"FW-1.2\"", snapshot);
        var withoutFirmware = MachineSnapshot.Create(
            [Evaluate(Ata((5, "Reallocated_Sector_Ct", 0))).Values.First()], isVirtualMachine: false, Now, "0.3.0").ToJson();
        Assert.DoesNotContain("firmware", withoutFirmware);
    }
}
