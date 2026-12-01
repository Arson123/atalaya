using System.Text.Json.Nodes;
using Atalaya.Core;

namespace Atalaya.Tests;

public sealed class CollectorInputTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(1);

    private static readonly SmartctlResult[] Results =
    [
        new(new("/dev/sda", "ata"), SmartctlOutcome.Read, """{ "a": "ñ" }"""),
        new(new("/dev/sdb", "ata"), SmartctlOutcome.Standby, null),
        new(new("/dev/sdc", "ata"), SmartctlOutcome.Failed, null),
    ];

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");
    private readonly string _file;

    public CollectorInputTests()
    {
        Directory.CreateDirectory(_directory);
        _file = Path.Combine(_directory, "smart.json");
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private SmartReport? Read(double ageMinutes = 0) => SmartReport.Read(_file, Now.AddMinutes(ageMinutes), MaxAge);

    [Fact]
    public void SmartReport_RoundTripIsCompleteAndLeavesNoTemporaryFiles()
    {
        SmartReport.Write(_file, new(Now.AddHours(-1), []));
        SmartReport.Write(_file, new(Now, Results));

        var report = Read()!;

        Assert.Equal(Now, report.Time);
        Assert.Equal(Results, report.Results!);
        Assert.Equal([_file], Directory.GetFiles(_directory));
    }

    [Fact]
    public void SmartReport_FailedScanIsDifferentFromNoDisks()
    {
        SmartReport.Write(_file, new(Now, null));
        Assert.Null(Read()!.Results);

        SmartReport.Write(_file, new(Now, []));
        Assert.Empty(Read()!.Results!);
    }

    [Theory]
    [InlineData(60, true)]
    [InlineData(60.1, false)]
    [InlineData(-1, true)]
    [InlineData(-1.1, false)]
    public void CA01_OldOrFutureSmartReport_IsRejected(double ageMinutes, bool valid)
    {
        SmartReport.Write(_file, new(Now, Results));

        Assert.Equal(valid, Read(ageMinutes) is not null);
    }

    [Fact]
    public void CA01_MissingOrInvalidSmartReport_IsRejected()
    {
        Assert.Null(Read());

        SmartReport.Write(_file, new(Now, Results));
        var valid = File.ReadAllText(_file);

        string Change(Action<JsonObject> change)
        {
            var json = JsonNode.Parse(valid)!.AsObject();
            change(json);
            return json.ToJsonString();
        }

        string[] invalid =
        [
            "",
            "null",
            "{}",
            valid[..^5],
            Change(j => j.Remove("time")),
            Change(j => j.Remove("results")),
            Change(j => j["results"]!.AsArray().Add(null)),
            Change(j => j["results"]![0]!["device"] = null),
            Change(j => j["results"]![0]!["outcome"] = "Otro"),
            Change(j => j["results"]![0]!["outcome"] = 0),
            Change(j => j["results"]![0]!["json"] = null),
            Change(j => j["results"]![1]!["json"] = "{}"),
            new string(' ', SmartReport.MaxBytes + 1),
        ];
        Assert.All(invalid, content =>
        {
            File.WriteAllText(_file, content);
            Assert.Null(Read());
        });
    }

    [Fact]
    public void CA01_LockedSmartReport_IsRejected()
    {
        SmartReport.Write(_file, new(Now, Results));
        using var locked = new FileStream(_file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.Null(Read());
    }

    [Fact]
    public void PluginOutput_KeepsMissingDataDifferentFromZeroOrEmpty()
    {
        var memory = new MemoryInput(
            [new("DIMM_A", 16)], null, null, [new(Now, MemoryTestOutcome.Failed)], [], null);

        var copy = PluginOutput.Parse<MemoryInput>(PluginOutput.ToJson(memory))!.Value!;

        Assert.Equal(memory.Modules!, copy.Modules!);
        Assert.Null(copy.Baseline);
        Assert.Null(copy.HasEcc);
        Assert.Equal(memory.Tests!, copy.Tests!);
        Assert.Empty(copy.Crashes!);
        Assert.Null(copy.WheaEvents);
    }

    [Fact]
    public void PluginOutput_KeepsGpuFailureUnsupportedAndZeroDifferent()
    {
        var gpu = new GpuInput(
            "ID", null, 0m, SourceValue.NotSupported, SourceValue.Failed, 1.5m, 0m, SourceValue.Failed,
            SourceValue.NotSupported, 3m, 0m, SourceValue.Failed, 1m);

        Assert.Equal(gpu, PluginOutput.Parse<GpuInput>(PluginOutput.ToJson(gpu))!.Value);
    }

    [Fact]
    public void PluginOutput_NullValueIsDifferentFromInvalidOutput()
    {
        var failedRead = PluginOutput.Parse<List<BatteryInput>>(PluginOutput.ToJson<List<BatteryInput>?>(null));
        Assert.NotNull(failedRead);
        Assert.Null(failedRead.Value);

        Assert.Empty(PluginOutput.Parse<List<BatteryInput>>(PluginOutput.ToJson(new List<BatteryInput>()))!.Value!);
        Assert.Null(PluginOutput.Parse<bool?>(PluginOutput.ToJson<bool?>(null))!.Value);
        Assert.False(PluginOutput.Parse<bool?>(PluginOutput.ToJson<bool?>(false))!.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{ "value": { } }""")]
    [InlineData("""{ "value": [ { "temperatureC": 0 } ] }""")]
    [InlineData("""{ "value": null, "otro": 1 }""")]
    [InlineData("""texto inesperado { "value": null }""")]
    public void CA01_InvalidPluginOutput_IsRejected(string json) =>
        Assert.Null(PluginOutput.Parse<List<GpuInput>>(json));

    [Theory]
    [InlineData("""{ "value": "5" }""")]
    [InlineData("""{ "notSupported": false }""")]
    [InlineData("""{ "value": 1, "notSupported": true }""")]
    [InlineData("""{ "otro": 1 }""")]
    [InlineData("5")]
    [InlineData("null")]
    public void CA01_InvalidSourceValue_IsRejected(string value) =>
        Assert.Null(PluginOutput.Parse<SourceValue>($$"""{ "value": {{value}} }"""));

    [Fact]
    public void CA01_NullItemInPluginList_IsRejected() =>
        Assert.Null(PluginOutput.Parse<List<BatteryInput>>("""{ "value": [ null ] }"""));
}
