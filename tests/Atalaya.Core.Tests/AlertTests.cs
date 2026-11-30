using Atalaya.Core;

namespace Atalaya.Tests;

public sealed class AlertTests : IDisposable
{
    private const int UnknownCycles = 3;
    private const int RecoveryCycles = 3;
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}.db");

    private static readonly Indicator Ok = new(HealthStatus.Ok);
    private static readonly Indicator Warning = new(HealthStatus.Warning);
    private static readonly Indicator Critical = new(HealthStatus.Critical);
    private static readonly Indicator Failed = new(HealthStatus.Unknown, UnknownReason.ReadFailed);
    private static readonly Indicator Unsupported = new(HealthStatus.Unknown, UnknownReason.NotSupported);

    public void Dispose() => File.Delete(_path);

    private static List<HealthStatus?> Run(params Indicator[] indicators)
    {
        var state = AlertState.Initial;
        var notifications = new List<HealthStatus?>();
        foreach (var indicator in indicators)
        {
            (state, var notify) = AlertRules.Next(state, indicator, UnknownCycles, RecoveryCycles);
            notifications.Add(notify);
        }
        return notifications;
    }

    [Fact]
    public void RepeatedProblem_NotifiesOnce() =>
        Assert.Equal([HealthStatus.Critical, null, null], Run(Critical, Critical, Critical));

    [Fact]
    public void Escalation_NotifiesAgainButDowngradeDoesNot() =>
        Assert.Equal(
            [HealthStatus.Warning, HealthStatus.Critical, null, null],
            Run(Warning, Critical, Warning, Critical));

    [Fact]
    public void FlappingValue_DoesNotRepeatAlert() =>
        Assert.Equal(
            [HealthStatus.Warning, null, null, null, null, null],
            Run(Warning, Ok, Ok, Warning, Ok, Warning));

    [Fact]
    public void NewProblemAfterRecovery_NotifiesAgain() =>
        Assert.Equal(
            [HealthStatus.Warning, null, null, null, HealthStatus.Warning],
            Run(Warning, Ok, Ok, Ok, Warning));

    [Fact]
    public void Unknown_NotifiesOnceAfterConfiguredCycles() =>
        Assert.Equal([null, null, HealthStatus.Unknown, null], Run(Failed, Failed, Failed, Failed));

    [Fact]
    public void Unknown_FlappingSource_DoesNotRepeatAlert() =>
        Assert.Equal(
            [null, null, HealthStatus.Unknown, null, null, null, null],
            Run(Failed, Failed, Failed, Ok, Failed, Failed, Failed));

    [Fact]
    public void Unknown_NotifiesAgainAfterSourceRecoversEvenIfItStaysInWarning() =>
        Assert.Equal(
            [null, null, HealthStatus.Unknown, HealthStatus.Warning, null, null, null, null, HealthStatus.Unknown],
            Run(Failed, Failed, Failed, Warning, Warning, Warning, Failed, Failed, Failed));

    [Fact]
    public void Unknown_DoesNotCloseActiveProblem() =>
        Assert.Equal(
            [HealthStatus.Critical, null, null, HealthStatus.Unknown, null],
            Run(Critical, Failed, Failed, Failed, Critical));

    [Fact]
    public void KnownLimitation_NeverNotifies() =>
        Assert.All(Run(Unsupported, Unsupported, Unsupported, Unsupported), Assert.Null);

    [Fact]
    public void State_SurvivesRestartWithoutRepeatingAlert()
    {
        var (state, first) = AlertRules.Next(AlertState.Initial, Critical, UnknownCycles, RecoveryCycles);
        using (var store = new HistoryStore(_path))
        {
            Assert.Equal(AlertState.Initial, store.ReadAlertState("disco-1", "ata.197.growth"));
            store.SaveAlertState("disco-1", "ata.197.growth", state);
        }

        using var reopened = new HistoryStore(_path);
        var restored = reopened.ReadAlertState("disco-1", "ata.197.growth");
        var (_, second) = AlertRules.Next(restored, Critical, UnknownCycles, RecoveryCycles);

        Assert.Equal(HealthStatus.Critical, first);
        Assert.Equal(state, restored);
        Assert.Null(second);
        Assert.Equal(AlertState.Initial, reopened.ReadAlertState("disco-2", "ata.197.growth"));
    }
}
