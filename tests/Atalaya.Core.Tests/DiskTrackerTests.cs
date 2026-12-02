using Atalaya.Core;

namespace Atalaya.Tests;

public sealed class DiskTrackerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly AtalayaConfig Config = AtalayaConfig.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "atalaya.json")));

    private static readonly WindowsDiskInput DiskA = new("MODELO:A", "MODELO", 0, IsExternal: false);
    private static readonly WindowsDiskInput DiskB = new("MODELO:B", "MODELO", 0, IsExternal: false);
    private static readonly WindowsDiskInput Usb = new("USB:U", "USB", 0, IsExternal: true);

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}.db");
    private HistoryStore _history;
    private DiskTracker _tracker;

    public DiskTrackerTests()
    {
        _history = new HistoryStore(_path);
        _tracker = new DiskTracker(Config, _history, "0.1.0");
    }

    public void Dispose()
    {
        _history.Dispose();
        File.Delete(_path);
    }

    private void Restart()
    {
        _history.Dispose();
        _history = new HistoryStore(_path);
        _tracker = new DiskTracker(Config, _history, "0.1.0");
    }

    private static SmartctlResult Read(string serial, string device = "/dev/sda") => new(
        new(device, "ata"), SmartctlOutcome.Read,
        $$"""
        {
          "device": { "protocol": "ATA" }, "model_name": "MODELO", "serial_number": "{{serial}}",
          "smart_status": { "passed": true },
          "ata_smart_attributes": { "table": [ { "id": 9, "name": "Power_On_Hours", "raw": { "value": 1, "string": "1" } } ] },
          "ata_smart_self_test_log": { "standard": { "count": 0 } }
        }
        """);

    private static SmartctlResult Without(SmartctlOutcome outcome, string device = "/dev/sdb") =>
        new(new(device, "ata"), outcome, null);

    private IReadOnlyList<Reading> Evaluate(
        double hours, IReadOnlyList<SmartctlResult>? smart, params WindowsDiskInput[]? windows) =>
        _tracker.Evaluate(smart, windows, Now.AddHours(hours));

    private static HealthStatus Status(IEnumerable<Reading> readings) =>
        Rollup.Component([.. readings.Select(r => r.Indicator).OfType<Indicator>()]).Status;

    private static List<string?> Unreadable(IEnumerable<Reading> readings) =>
        [.. readings.Where(r => r.Metric == "disk.read").Select(r => r.Context.StableId)];

    [Fact]
    public void AllDisksRead_IsOk() =>
        Assert.Equal(HealthStatus.Ok, Status(Evaluate(0, [Read("A"), Read("B", "/dev/sdb")], DiskA, DiskB)));

    [Fact]
    public void CA01_DiskSeenOnlyByWindows_IsUnknownEvenIfWindowsSaysHealthy()
    {
        var readings = Evaluate(0, [Read("A")], DiskA, DiskB);

        Assert.Equal(["MODELO:B"], Unreadable(readings));
        Assert.Equal(HealthStatus.Unknown, Status(readings));
    }

    [Fact]
    public void CA01_MissingSources_AreUnknown()
    {
        Assert.Equal(HealthStatus.Unknown, Status(Evaluate(0, null, DiskA)));
        Assert.Equal(HealthStatus.Unknown, Status(_tracker.Evaluate([Read("A")], null, Now)));
        Assert.Equal(HealthStatus.Unknown, Status(_tracker.Evaluate(null, null, Now)));
        Assert.Equal(HealthStatus.Unknown, Status(Evaluate(0, [], DiskA)));
    }

    [Fact]
    public void StandbyDisk_KeepsLastReadingWithItsDateForLimitedTime()
    {
        Evaluate(0, [Read("A"), Read("B", "/dev/sdb")], DiskA, DiskB);

        var recent = Evaluate(24, [Read("A"), Without(SmartctlOutcome.Standby)], DiskA, DiskB);
        Assert.Equal(HealthStatus.Ok, Status(recent));
        Assert.Equal(
            Now, recent.Single(r => r.Metric == "smart.failed" && r.Context.StableId == "MODELO:B").Context.Timestamp);

        // Reutilizar la lectura no renueva su fecha.
        var expired = Evaluate(24.1, [Read("A"), Without(SmartctlOutcome.Standby)], DiskA, DiskB);
        Assert.Equal(["MODELO:B"], Unreadable(expired));
    }

    [Fact]
    public void StandbyDisk_WithoutPreviousReading_IsUnknownAndExplainsWhy()
    {
        var readings = Evaluate(0, [Read("A"), Without(SmartctlOutcome.Standby)], DiskA, DiskB);

        Assert.Equal(["MODELO:B"], Unreadable(readings));
        Assert.Equal(HealthStatus.Unknown, Status(readings));
        var reading = readings.Single(r => r.Metric == "disk.read");
        Assert.Equal(UnknownReason.Standby, reading.Indicator!.Reason);
        Assert.Contains("en reposo", reading.Explanation);
    }

    [Fact]
    public void StandbyDisk_KeepsItsLastReadingAfterRestartButNotItsExpiredOne()
    {
        Evaluate(0, [Read("A"), Read("B", "/dev/sdb")], DiskA, DiskB);
        Restart();

        var recent = Evaluate(24, [Read("A"), Without(SmartctlOutcome.Standby)], DiskA, DiskB);
        Assert.Equal(HealthStatus.Ok, Status(recent));
        Assert.Equal(
            Now, recent.Single(r => r.Metric == "smart.failed" && r.Context.StableId == "MODELO:B").Context.Timestamp);

        Restart();
        Assert.Equal(
            ["MODELO:B"],
            Unreadable(Evaluate(24.1, [Read("A"), Without(SmartctlOutcome.Standby)], DiskA, DiskB)));
    }

    [Fact]
    public void FailedOrUnidentifiedDisk_NeverUsesStoredReadingAfterRestart()
    {
        Evaluate(0, [Read("A"), Read("B", "/dev/sdb")], DiskA, DiskB);
        Restart();

        Assert.Equal(
            ["MODELO:B"],
            Unreadable(Evaluate(1, [Read("A"), Without(SmartctlOutcome.Failed)], DiskA, DiskB)));
        Assert.Equal(
            ["MODELO:A", "MODELO:B"], Unreadable(Evaluate(1, [Without(SmartctlOutcome.Standby)], DiskA, DiskB)));
    }

    [Fact]
    public void Rotation_DeletesOldStoredReadings()
    {
        Evaluate(0, [Read("A")], DiskA);
        _history.DeleteBefore(Now.AddHours(1));
        Restart();

        Assert.Equal(["MODELO:A"], Unreadable(Evaluate(2, [Without(SmartctlOutcome.Standby, "/dev/sda")], DiskA)));
    }

    [Fact]
    public void StandbyDisk_ThatCannotBeIdentified_IsUnknown()
    {
        Evaluate(0, [Read("A"), Read("B", "/dev/sdb")], DiskA, DiskB);

        // Faltan dos discos, pero solo uno está en reposo: no se sabe cuál.
        Assert.Equal(
            ["MODELO:A", "MODELO:B"], Unreadable(Evaluate(1, [Without(SmartctlOutcome.Standby)], DiskA, DiskB)));
        // Uno en reposo y otro con fallo: tampoco se sabe cuál es cada uno.
        Assert.Equal(
            HealthStatus.Unknown,
            Status(Evaluate(
                1, [Without(SmartctlOutcome.Standby), Without(SmartctlOutcome.Failed, "/dev/sda")], DiskA, DiskB)));
        // Windows no muestra el disco que está en reposo.
        Assert.Equal(
            HealthStatus.Unknown, Status(Evaluate(1, [Read("A"), Without(SmartctlOutcome.Standby)], DiskA)));
    }

    [Fact]
    public void AllDisksInStandby_KeepTheirOwnReadings()
    {
        Evaluate(0, [Read("A"), Read("B", "/dev/sdb")], DiskA, DiskB);

        var readings = Evaluate(
            1, [Without(SmartctlOutcome.Standby, "/dev/sda"), Without(SmartctlOutcome.Standby)], DiskA, DiskB);

        Assert.Equal(HealthStatus.Ok, Status(readings));
        Assert.Equal(2, readings.Count(r => r.Metric == "smart.failed"));
    }

    [Fact]
    public void FailedRead_NeverUsesPreviousReading()
    {
        Evaluate(0, [Read("A")], DiskA);

        var readings = Evaluate(1, [Without(SmartctlOutcome.Failed, "/dev/sda")], DiskA);

        Assert.DoesNotContain(readings, r => r.Metric == "smart.failed");
        Assert.Equal(HealthStatus.Unknown, Status(readings));
    }

    [Fact]
    public void MissingInternalDisk_IsUnknownEvenAfterRestart()
    {
        Evaluate(0, [Read("A"), Read("B", "/dev/sdb")], DiskA, DiskB);
        Restart();

        var readings = Evaluate(1, [Read("A")], DiskA);

        Assert.Equal(["MODELO:B"], Unreadable(readings));
        Assert.Equal(HealthStatus.Unknown, Status(readings));

        // Al volver a conectarlo, deja de faltar.
        Assert.Empty(Unreadable(Evaluate(2, [Read("A"), Read("B", "/dev/sdb")], DiskA, DiskB)));
    }

    [Fact]
    public void RemovedExternalDisk_IsShownButDoesNotCount()
    {
        Evaluate(0, [Read("A")], DiskA, Usb);

        var readings = Evaluate(1, [Read("A")], DiskA);

        var removed = readings.Single(r => r.Metric == "disk.connected");
        Assert.Equal("USB:U", removed.Context.StableId);
        Assert.Equal(0, removed.Value);
        Assert.Null(removed.Indicator);
        Assert.Equal(HealthStatus.Ok, Status(readings));
    }

    [Fact]
    public void DiskOfUnknownType_IsTreatedAsInternal()
    {
        Evaluate(0, [Read("A"), Read("B", "/dev/sdb")], DiskA, DiskB with { IsExternal = null });

        Assert.Equal(["MODELO:B"], Unreadable(Evaluate(1, [Read("A")], DiskA)));
    }

    [Fact]
    public void DifferentSerialFormat_IsPairedByModel_ButEachReadingCoversOneDisk()
    {
        var first = DiskA with { Id = "MODELO:0000_0000_0000_000A." };
        var second = DiskB with { Id = "MODELO:0000_0000_0000_000B." };

        Assert.Equal(HealthStatus.Ok, Status(Evaluate(0, [Read("A")], first)));
        Assert.Equal(HealthStatus.Ok, Status(Evaluate(1, [Read("A"), Read("B", "/dev/sdb")], first, second)));
        Assert.Single(Unreadable(Evaluate(2, [Read("A")], first, second)));
        // La lectura de un modelo no puede cubrir un disco de otro modelo.
        Assert.Equal(
            ["OTRO:X"], Unreadable(Evaluate(3, [Read("A"), Read("B", "/dev/sdb")], first, second,
                new WindowsDiskInput("OTRO:X", "OTRO", 0, IsExternal: false))));
    }

    [Fact]
    public void DiskPairedOnlyByModel_DoesNotReuseReadingInStandby()
    {
        var disk = DiskA with { Id = "MODELO:0000_0000_0000_000A." };
        Evaluate(0, [Read("A")], disk);

        Assert.Equal([disk.Id], Unreadable(Evaluate(1, [Without(SmartctlOutcome.Standby)], disk)));
    }

    [Fact]
    public void AcceptedRemoval_StopsReportingMissingDisk()
    {
        Evaluate(0, [Read("A"), Read("B", "/dev/sdb")], DiskA, DiskB);

        _history.ForgetDisk("MODELO:B");

        Assert.Equal(HealthStatus.Ok, Status(Evaluate(1, [Read("A")], DiskA)));
    }

    [Fact]
    public void Linux_HasNoSystemHealth_ButADiskWithoutSmartIsStillUnknown()
    {
        var tracker = new DiskTracker(Config, _history, "0.1.0", reportsSystemHealth: false, systemName: "Linux");
        WindowsDiskInput Linux(WindowsDiskInput disk) => disk with { HealthStatus = null };

        var healthy = tracker.Evaluate([Read("A")], [Linux(DiskA)], Now);
        Assert.Equal(HealthStatus.Ok, Status(healthy));
        Assert.DoesNotContain(healthy, r => r.Metric == "disk.windows_health");

        var missing = tracker.Evaluate([Read("A")], [Linux(DiskA), Linux(DiskB)], Now.AddHours(1));
        Assert.Equal(["MODELO:B"], Unreadable(missing));
        Assert.All(missing.Where(r => r.Metric == "disk.read"), r => Assert.Equal("smartctl y Linux", r.Context.DataSource));
    }
}
