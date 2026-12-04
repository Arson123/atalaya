using Atalaya.Core;
using Atalaya.Core.Active;

namespace Atalaya.Tests;

/// <summary>Diagnóstico de memoria fuera del sistema (HU-041): solo con síntomas o un caso de soporte, y autorizado.</summary>
public sealed class OfflineDiagnosticTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 7, 4, 3, 0, 0, TimeSpan.Zero);

    private static readonly ActiveTestSettings Allowed =
        new(true, [OfflineDiagnostic.MemoryId], new MaintenanceWindow(["saturday"], "02:00", "05:00"));

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");

    private int _started;

    public OfflineDiagnosticTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private sealed class Confirming : IActiveTestConsole
    {
        public List<string> Shown { get; } = [];

        public bool IsInteractive => true;

        public void Show(string text) => Shown.Add(text);

        public bool Confirm(string question) => true;
    }

    private static SnapshotReading Reading(string metric, HealthStatus? status) =>
        new(metric, null, null, 1, null, null, status, null, null, "prueba", Now);

    private static MachineSnapshot Snapshot(DateTimeOffset? timestamp = null, params (string Component, SnapshotReading Reading)[] readings) =>
        new(HealthStatus.Ok, 1, 1, timestamp ?? Now, "prueba",
            [.. readings.GroupBy(r => r.Component).Select(g => new ComponentSnapshot(g.Key, null, 1, 1, [.. g.Select(r => r.Reading)]))],
            []);

    private ActiveTestDefinition Memory => OfflineDiagnostic.Memory(
        TimeSpan.FromMinutes(30),
        _ =>
        {
            _started++;
            return Task.FromResult("se abrió el diagnóstico");
        });

    private Task<ActiveTestRecord> Run(MachineSnapshot? snapshot, string? supportCase = null, bool scheduled = false) =>
        OfflineDiagnostic.RunAsync(
            supportCase, scheduled, snapshot, Memory, Allowed, "admin", () => Now, TimeZoneInfo.Utc, new Confirming(),
            Path.Combine(_directory, "active-test.lock"), CancellationToken.None);

    [Fact]
    public void Symptoms_AreRamProblems_OrSeriousCpuErrors()
    {
        var snapshot = Snapshot(
            null,
            ("memory", Reading("memory.crashes", HealthStatus.Warning)),
            ("memory", Reading("memory.test.age_days", HealthStatus.Unknown)),
            ("memory", Reading("memory.ecc", null)),
            ("cpu", Reading("whea.18.count", HealthStatus.Critical)),
            ("cpu", Reading("cpu.mce.uncorrected", HealthStatus.Critical)),
            ("cpu", Reading("cpu.firmware_limit.count_1h", HealthStatus.Warning)),
            ("disk", Reading("ata.5.raw", HealthStatus.Critical)));

        Assert.Equal(
            ["memory.crashes (Warning)", "whea.18.count (Critical)", "cpu.mce.uncorrected (Critical)"],
            OfflineDiagnostic.FindSymptoms(snapshot, Now));
        Assert.Empty(OfflineDiagnostic.FindSymptoms(Snapshot(null, ("memory", Reading("memory.crashes", HealthStatus.Ok))), Now)!);
    }

    [Fact]
    public void Symptoms_CannotBeConfirmed_WithoutRecentData()
    {
        Assert.Null(OfflineDiagnostic.FindSymptoms(null, Now));
        Assert.Null(OfflineDiagnostic.FindSymptoms(Snapshot(Now.AddMinutes(-10), ("memory", Reading("memory.crashes", HealthStatus.Warning))), Now));
    }

    [Fact]
    public async Task WithoutSymptomsOrACase_ItIsRejected()
    {
        var record = await Run(Snapshot(null, ("memory", Reading("memory.crashes", HealthStatus.Ok))));

        Assert.Equal(ActiveTestOutcome.Rejected, record.Outcome);
        Assert.Contains("no hay síntomas", record.Detail);
        Assert.Equal(0, _started);
    }

    [Fact]
    public async Task WithSymptoms_ItStartsOutsideTheSystem_AndRecordsWhy()
    {
        var record = await Run(Snapshot(null, ("memory", Reading("memory.crashes", HealthStatus.Warning))));

        Assert.Equal(ActiveTestOutcome.StartedOffline, record.Outcome);
        Assert.Equal(1, _started);
        Assert.Contains("se abrió el diagnóstico", record.Detail);
        Assert.Contains("síntomas: memory.crashes (Warning)", record.Detail);
    }

    [Fact]
    public async Task WithoutTheService_ACaseIsNeeded()
    {
        var rejected = await Run(snapshot: null);
        Assert.Equal(ActiveTestOutcome.Rejected, rejected.Outcome);
        Assert.Contains("--case", rejected.Detail);

        var withCase = await Run(snapshot: null, supportCase: "INC-2026-0042");
        Assert.Equal(ActiveTestOutcome.StartedOffline, withCase.Outcome);
        Assert.Contains("caso de soporte: INC-2026-0042", withCase.Detail);
    }

    [Fact]
    public async Task ItIsManualOnly()
    {
        var record = await Run(Snapshot(null, ("memory", Reading("memory.crashes", HealthStatus.Warning))), scheduled: true);

        Assert.Equal(ActiveTestOutcome.Rejected, record.Outcome);
        Assert.Contains("solo se puede pedir a mano", record.Detail);
        Assert.Equal(0, _started);
    }

    [Fact]
    public async Task ItNeedsTheUsualAuthorization()
    {
        var record = await OfflineDiagnostic.RunAsync(
            "INC-1", false, null, Memory, new ActiveTestSettings(true, [], null), "admin", () => Now, TimeZoneInfo.Utc,
            new Confirming(), Path.Combine(_directory, "active-test.lock"), CancellationToken.None);

        Assert.Equal(ActiveTestOutcome.Rejected, record.Outcome);
        Assert.Contains("no está permitida", record.Detail);
    }

    [Theory]
    [InlineData("INC-2026-0042", true)]
    [InlineData("Caso 15 de soporte técnico", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("línea\notra", false)]
    [InlineData("\u001b[31mrojo", false)]
    public void TheCase_IsShortPrintableText(string text, bool valid) =>
        Assert.Equal(valid, OfflineDiagnostic.IsValidCase(text));

    [Fact]
    public void TheCase_HasAtMost64Characters()
    {
        Assert.True(OfflineDiagnostic.IsValidCase(new string('a', 64)));
        Assert.False(OfflineDiagnostic.IsValidCase(new string('a', 65)));
    }

    [Fact]
    public void OnLinux_ItExplainsHowToRunMemtestAndRecordTheResult() =>
        Assert.Contains("sudo atalaya --memory-test", OfflineDiagnostic.LinuxInstructions);
}
