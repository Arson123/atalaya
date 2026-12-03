using Atalaya.Core;

namespace Atalaya.Tests;

/// <summary>RG-04: la redundancia matiza el resumen, pero nunca oculta el estado de un disco.</summary>
public class RaidTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private static Reading Disk(string id, HealthStatus status) => status == HealthStatus.Unknown
        ? Reading.Unknown(Context(id), "disk.read", UnknownReason.ReadFailed)
        : Reading.Reported(Context(id), "ata.5.raw", status, 1, null, "prueba");

    private static ReadingContext Context(string id) => new("disk", id, "MODELO", "smartctl", Now, "0.3.0");

    private static RaidVolumeInput Volume(
        string level, int redundancy, params string[] disks) =>
        new("VOL-1", "md0", level, redundancy, 0, RaidState.Ok, [.. disks.Select(d => new RaidMemberInput(d, true))]);

    private static IReadOnlyList<Reading> Evaluate(IReadOnlyList<RaidVolumeInput>? volumes, params Reading[] disks) =>
        RaidEvaluator.Evaluate(volumes, disks, Now, "0.3.0", "md");

    private static Reading VolumeReading(IReadOnlyList<Reading> readings) =>
        Assert.Single(readings, r => r.Metric == "raid.volume");

    private static HealthStatus Summary(IReadOnlyList<Reading> readings) =>
        Rollup.Component([.. readings.Select(r => r.Indicator).OfType<Indicator>()]).Status;

    [Fact]
    public void Raid1_OneCriticalDisk_IsWarningWithoutHidingTheDisk()
    {
        var readings = Evaluate([Volume("raid1", 1, "A", "B")], Disk("A", HealthStatus.Critical), Disk("B", HealthStatus.Ok));

        Assert.Equal(HealthStatus.Warning, VolumeReading(readings).Indicator!.Status);
        Assert.Contains("sigue protegido", VolumeReading(readings).Explanation);
        var disk = Assert.Single(readings, r => r.Context.StableId == "A");
        Assert.Equal(HealthStatus.Critical, disk.Indicator!.Status);
        Assert.True(disk.Indicator.IsProtectedByRedundancy);
        Assert.Equal(HealthStatus.Warning, Summary(readings));
    }

    [Fact]
    public void Raid1_BothDisksCritical_IsCritical()
    {
        var readings = Evaluate(
            [Volume("raid1", 1, "A", "B")], Disk("A", HealthStatus.Critical), Disk("B", HealthStatus.Critical));

        Assert.Equal(HealthStatus.Critical, VolumeReading(readings).Indicator!.Status);
        Assert.Equal(HealthStatus.Critical, Summary(readings));
        Assert.DoesNotContain(readings, r => r.Indicator?.IsProtectedByRedundancy == true);
    }

    [Fact]
    public void DegradedRaid1_WithACriticalDisk_IsCritical()
    {
        var degraded = Volume("raid1", 1, "A") with { Missing = 1, State = RaidState.Degraded };

        var readings = Evaluate([degraded], Disk("A", HealthStatus.Critical));

        Assert.Equal(HealthStatus.Critical, VolumeReading(readings).Indicator!.Status);
        Assert.Equal(HealthStatus.Critical, Summary(readings));
    }

    [Fact]
    public void Raid6_TwoCriticalDisks_IsStillProtected()
    {
        var readings = Evaluate(
            [Volume("raid6", 2, "A", "B", "C", "D")],
            Disk("A", HealthStatus.Critical), Disk("B", HealthStatus.Critical),
            Disk("C", HealthStatus.Ok), Disk("D", HealthStatus.Ok));

        Assert.Equal(HealthStatus.Warning, VolumeReading(readings).Indicator!.Status);
        Assert.Equal(HealthStatus.Warning, Summary(readings));
    }

    [Fact]
    public void Raid0_CriticalDisk_IsCritical()
    {
        var readings = Evaluate([Volume("raid0", 0, "A", "B")], Disk("A", HealthStatus.Critical), Disk("B", HealthStatus.Ok));

        Assert.Equal(HealthStatus.Critical, VolumeReading(readings).Indicator!.Status);
        Assert.Equal(HealthStatus.Critical, Summary(readings));
    }

    [Fact]
    public void VolumeState_DecidesWhenTheDisksAreFine()
    {
        RaidVolumeInput Healthy() => Volume("raid1", 1, "A", "B");
        Reading[] disks = [Disk("A", HealthStatus.Ok), Disk("B", HealthStatus.Ok)];

        Assert.Equal(HealthStatus.Ok, VolumeReading(Evaluate([Healthy()], disks)).Indicator!.Status);
        var degraded = VolumeReading(Evaluate([Healthy() with { Missing = 1, State = RaidState.Degraded }], disks));
        Assert.Equal(HealthStatus.Warning, degraded.Indicator!.Status);
        Assert.Equal(
            HealthStatus.Critical,
            VolumeReading(Evaluate([Healthy() with { State = RaidState.Failed }], disks)).Indicator!.Status);
        Assert.Equal(
            HealthStatus.Unknown,
            VolumeReading(Evaluate([Healthy() with { State = RaidState.Unknown }], disks)).Indicator!.Status);
        Assert.Equal(
            HealthStatus.Warning,
            VolumeReading(Evaluate([Healthy()], Disk("A", HealthStatus.Warning), Disk("B", HealthStatus.Ok)))
                .Indicator!.Status);
    }

    [Fact]
    public void UnknownRedundancy_IsNeverTreatedAsProtected()
    {
        // Windows no dice cuánta redundancia queda en un espacio que no está sano.
        var volume = Volume("Mirror", 1, "A", "B") with { Missing = null, State = RaidState.Degraded };

        var readings = Evaluate([volume], Disk("A", HealthStatus.Critical), Disk("B", HealthStatus.Ok));

        Assert.Equal(HealthStatus.Critical, VolumeReading(readings).Indicator!.Status);
    }

    [Fact]
    public void DiskInTwoVolumes_IsOnlySoftenedIfBothAreProtected()
    {
        var protectedVolume = Volume("raid1", 1, "A", "B");
        var striped = Volume("raid0", 0, "A", "C") with { Id = "VOL-2", Name = "md1" };

        var readings = Evaluate(
            [protectedVolume, striped],
            Disk("A", HealthStatus.Critical), Disk("B", HealthStatus.Ok), Disk("C", HealthStatus.Ok));

        Assert.False(Assert.Single(readings, r => r.Context.StableId == "A").Indicator!.IsProtectedByRedundancy);
        Assert.Equal(HealthStatus.Critical, Summary(readings));
    }

    [Fact]
    public void UnknownOrUnidentifiedMember_MakesTheVolumeUnknown()
    {
        Assert.Equal(
            HealthStatus.Unknown,
            VolumeReading(Evaluate([Volume("raid1", 1, "A", "B")], Disk("A", HealthStatus.Ok), Disk("B", HealthStatus.Unknown)))
                .Indicator!.Status);

        var unidentified = Volume("raid1", 1, "A") with { Members = [new("A", true), new(null, true)] };
        Assert.Equal(
            HealthStatus.Unknown, VolumeReading(Evaluate([unidentified], Disk("A", HealthStatus.Ok))).Indicator!.Status);
    }

    [Fact]
    public void CriticalDisk_WithAnUnreadablePartner_IsNotProtected()
    {
        // Si no se puede leer el otro disco, no se puede afirmar que los datos sigan a salvo.
        var readings = Evaluate(
            [Volume("raid1", 1, "A", "B")], Disk("A", HealthStatus.Critical), Disk("B", HealthStatus.Unknown));

        Assert.Equal(HealthStatus.Critical, VolumeReading(readings).Indicator!.Status);
        Assert.DoesNotContain(readings, r => r.Indicator?.IsProtectedByRedundancy == true);
    }

    [Fact]
    public void SpareDisks_DoNotCountAsMembers()
    {
        var withSpare = Volume("raid1", 1, "A", "B") with
        {
            Members = [new("A", true), new("B", true), new("C", false)],
        };

        var readings = Evaluate(
            [withSpare], Disk("A", HealthStatus.Ok), Disk("B", HealthStatus.Ok), Disk("C", HealthStatus.Critical));

        Assert.Equal(HealthStatus.Ok, VolumeReading(readings).Indicator!.Status);
        Assert.Equal(HealthStatus.Critical, Summary(readings));
    }

    [Fact]
    public void WithoutRaid_NothingChanges_AndAFailedReaderIsUnknown()
    {
        Reading[] disks = [Disk("A", HealthStatus.Critical)];

        Assert.Equal(disks, Evaluate([], disks));
        var failed = Evaluate(null, disks);
        Assert.Equal(UnknownReason.ReadFailed, Assert.Single(failed, r => r.Metric == "raid.read").Indicator!.Reason);
        Assert.Equal(HealthStatus.Critical, Summary(failed));
    }
}
