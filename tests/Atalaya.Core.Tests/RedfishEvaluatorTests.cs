using Atalaya.Core;
using Atalaya.Core.Redfish;

namespace Atalaya.Tests;

public sealed class RedfishEvaluatorTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly AtalayaConfig Config = AtalayaConfig.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "atalaya.json"))) with
    {
        Bmc = new BmcSettings("https://192.0.2.10", new string('A', 64)),
    };

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");
    private readonly HistoryStore _history;

    public RedfishEvaluatorTests()
    {
        Directory.CreateDirectory(_directory);
        _history = new HistoryStore(Path.Combine(_directory, "history.db"));
    }

    public void Dispose()
    {
        _history.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private static RedfishResource Resource(
        RedfishKind kind, string name, string? health, string? state = "Enabled", string? rollup = null) =>
        new(kind, $"/redfish/v1/{name}", $"redfish:/redfish/v1/{name}", null, name, state, health, rollup);

    private static BmcReport Report(
        IReadOnlyList<RedfishResource> resources, IReadOnlyList<RedfishLogEntry>? log = null, bool complete = true) =>
        new(Now, null, complete, false, resources, log ?? []);

    private IReadOnlyList<Reading> Evaluate(BmcReport? report, AtalayaConfig? config = null) =>
        RedfishEvaluator.Evaluate(report, Now, "0.3.0", config ?? Config, _history);

    private static Reading Single(IReadOnlyList<Reading> readings, string name) =>
        Assert.Single(readings, r => r.Metric == $"bmc.{name}");

    [Fact]
    public void Health_OkWarningCritical_GoToTheirComponents()
    {
        var readings = Evaluate(Report(
        [
            Resource(RedfishKind.Processor, "CPU0", "OK"),
            Resource(RedfishKind.Memory, "DIMM0", "Warning"),
            Resource(RedfishKind.PowerSupply, "PSU0", "Critical"),
            Resource(RedfishKind.Drive, "Disco", "OK"),
            Resource(RedfishKind.Fan, "Fan0", "OK"),
        ]));

        Assert.Equal(("cpu", HealthStatus.Ok), Pair(Single(readings, "processor.CPU0")));
        Assert.Equal(("memory", HealthStatus.Warning), Pair(Single(readings, "memory.DIMM0")));
        Assert.Equal(("power", HealthStatus.Critical), Pair(Single(readings, "powersupply.PSU0")));
        Assert.Equal(("disk", HealthStatus.Ok), Pair(Single(readings, "drive.Disco")));
        Assert.Equal(("sensors", HealthStatus.Ok), Pair(Single(readings, "fan.Fan0")));
        Assert.Contains("Health = Critical", Single(readings, "powersupply.PSU0").Explanation);
        Assert.Equal("Redfish", Single(readings, "processor.CPU0").Context.DataSource);

        static (string, HealthStatus) Pair(Reading r) => (r.Context.Component, r.Indicator!.Status);
    }

    [Fact]
    public void Rollup_OfSystemsAndChassis_IsEvaluated()
    {
        var readings = Evaluate(Report([Resource(RedfishKind.System, "Servidor", "OK", rollup: "Critical")]));

        Assert.Equal(HealthStatus.Ok, Single(readings, "system.Servidor").Indicator!.Status);
        Assert.Equal(HealthStatus.Critical, Single(readings, "system.Servidor.rollup").Indicator!.Status);
    }

    [Fact]
    public void Absent_IsNotExpected_AndDisabledIsNeverOk()
    {
        var readings = Evaluate(Report(
        [
            Resource(RedfishKind.Memory, "Vacia", "OK", state: "Absent"),
            Resource(RedfishKind.Memory, "Apagada", "OK", state: "Disabled"),
        ]));

        Assert.DoesNotContain(readings, r => r.Metric == "bmc.memory.Vacia");
        Assert.Null(Single(readings, "memory.Apagada").Indicator);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Excelente")]
    public void MissingOrUnknownHealth_IsUnknown(string? health) =>
        Assert.Equal(
            HealthStatus.Unknown,
            Single(Evaluate(Report([Resource(RedfishKind.Fan, "Fan0", health)])), "fan.Fan0").Indicator!.Status);

    [Fact]
    public void LogCritical_InWindow_IsWarning_AndFutureEntriesDoNotCount()
    {
        RedfishLogEntry Entry(double days, string severity) => new(Now.AddDays(days), severity);

        var recent = Evaluate(Report([], [Entry(-1, "Critical"), Entry(-2, "OK"), Entry(-40, "Critical")]));
        var count = Single(recent, "log.critical_count");
        Assert.Equal((1m, HealthStatus.Warning), (count.Value, count.Indicator!.Status));
        Assert.Contains("registro", count.Explanation);

        var future = Evaluate(Report([], [Entry(5, "Critical"), Entry(-40, "Critical")]));
        Assert.Equal(HealthStatus.Ok, Single(future, "log.critical_count").Indicator!.Status);
        Assert.Equal(1m, Single(future, "log.future_entries").Value);
    }

    [Fact]
    public void Error_OrIncompleteWalk_IsUnknown_AndKnownResourcesStayUnknown()
    {
        Evaluate(Report([Resource(RedfishKind.PowerSupply, "PSU0", "OK")]));

        var failed = Evaluate(new BmcReport(Now, "huella distinta del certificado del BMC", false, false, null, null));

        var read = Single(failed, "read");
        Assert.Equal(UnknownReason.ReadFailed, read.Indicator!.Reason);
        Assert.Contains("huella distinta", read.Explanation);
        Assert.Equal(HealthStatus.Unknown, Single(failed, "powersupply.PSU0").Indicator!.Status);

        var partial = Evaluate(Report([Resource(RedfishKind.PowerSupply, "PSU0", "OK")], complete: false));
        Assert.Contains("incompleto", Single(partial, "read").Explanation);
    }

    [Fact]
    public void WithoutBmc_NothingAppears_AndAMissingReportIsUnknown()
    {
        Assert.Empty(Evaluate(null, Config with { Bmc = null }));
        Assert.Empty(Evaluate(Report([Resource(RedfishKind.Fan, "Fan0", "OK")]), Config with { Bmc = null }));

        Assert.Equal(UnknownReason.ReadFailed, Single(Evaluate(null), "read").Indicator!.Reason);
    }
}
