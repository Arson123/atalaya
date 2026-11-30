using Atalaya.Core;

namespace Atalaya.Tests;

public class RollupTests
{
    private static Indicator Ok => new(HealthStatus.Ok);
    private static Indicator Warning => new(HealthStatus.Warning);
    private static Indicator Critical => new(HealthStatus.Critical);
    private static Indicator Unknown(UnknownReason reason) => new(HealthStatus.Unknown, reason);

    [Fact]
    public void Component_FollowsSeverityOrder()
    {
        var failed = Unknown(UnknownReason.ReadFailed);

        Assert.Equal(HealthStatus.Critical, Rollup.Component([Ok, failed, Warning, Critical]).Status);
        Assert.Equal(HealthStatus.Warning, Rollup.Component([Ok, failed, Warning]).Status);
        Assert.Equal(HealthStatus.Unknown, Rollup.Component([Ok, failed]).Status);
        Assert.Equal(HealthStatus.Ok, Rollup.Component([Ok, Ok]).Status);
    }

    [Theory]
    [InlineData(UnknownReason.ReadFailed)]
    [InlineData(UnknownReason.AwaitingSecondReading)]
    [InlineData(UnknownReason.MemoryTestMissing)]
    [InlineData(UnknownReason.MemoryTestExpired)]
    [InlineData(UnknownReason.VirtualMachine)]
    [InlineData(UnknownReason.Standby)]
    public void Component_UnknownThatMatters_IsNeverOk(UnknownReason reason)
    {
        Assert.Equal(HealthStatus.Unknown, Rollup.Component([Ok, Unknown(reason)]).Status);
    }

    [Theory]
    [InlineData(UnknownReason.NotSupported)]
    [InlineData(UnknownReason.NoReader)]
    public void Component_KnownLimitation_LowersCoverageButNotStatus(UnknownReason reason)
    {
        var result = Rollup.Component([Ok, Unknown(reason)]);

        Assert.Equal(new HealthSummary(HealthStatus.Ok, Read: 1, Expected: 2, AffectsParent: true), result);
    }

    [Fact]
    public void Component_WithOnlyKnownLimitations_IsUnknownButDoesNotAffectMachine()
    {
        var sensors = Rollup.Component([Unknown(UnknownReason.NoReader), Unknown(UnknownReason.NotSupported)]);

        Assert.Equal(new HealthSummary(HealthStatus.Unknown, Read: 0, Expected: 2, AffectsParent: false), sensors);

        var machine = Rollup.Machine([Rollup.Component([Ok]), sensors]);
        Assert.Equal(new HealthSummary(HealthStatus.Ok, Read: 1, Expected: 3, AffectsParent: true), machine);
    }

    [Fact]
    public void Component_WithoutIndicators_IsUnknownAndAffectsMachine()
    {
        var empty = Rollup.Component([]);

        Assert.Equal(new HealthSummary(HealthStatus.Unknown, Read: 0, Expected: 0, AffectsParent: true), empty);
        Assert.Equal(HealthStatus.Unknown, Rollup.Machine([Rollup.Component([Ok]), empty]).Status);
    }

    [Fact]
    public void Machine_WithoutValidData_IsNeverOk()
    {
        var sensors = Rollup.Component([Unknown(UnknownReason.NoReader)]);

        Assert.Equal(HealthStatus.Unknown, Rollup.Machine([]).Status);
        Assert.Equal(HealthStatus.Unknown, Rollup.Machine([sensors]).Status);
    }

    [Fact]
    public void Machine_VirtualMachine_IsAlwaysUnknown()
    {
        var machine = Rollup.Machine(
            [Rollup.Component([Ok]), Rollup.Component([Critical])], isVirtualMachine: true);

        Assert.Equal(new HealthSummary(HealthStatus.Unknown, Read: 2, Expected: 2, AffectsParent: true), machine);
    }

    [Fact]
    public void Indicator_RequiresReasonOnlyWhenUnknown()
    {
        Assert.Throws<ArgumentException>(() => new Indicator(HealthStatus.Unknown));
        Assert.Throws<ArgumentException>(() => new Indicator(HealthStatus.Ok, UnknownReason.ReadFailed));
        Assert.Throws<ArgumentException>(() => new Indicator((HealthStatus)99));
    }
}
