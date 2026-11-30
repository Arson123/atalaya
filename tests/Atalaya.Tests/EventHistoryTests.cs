using Atalaya.Core;
using Atalaya.Windows;

namespace Atalaya.Tests;

public sealed class EventHistoryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly AtalayaConfig Config = AtalayaConfig.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "atalaya.json")));

    private static readonly MemoryModule[] TwoModules = [new("DIMM_A", 16), new("DIMM_B", 16)];
    private static readonly MemoryInput Empty = new(TwoModules, null, false, [], [], []);

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}.db");
    private HistoryStore _history;

    public EventHistoryTests() => _history = new HistoryStore(_path);

    public void Dispose()
    {
        _history.Dispose();
        File.Delete(_path);
    }

    private void Restart()
    {
        _history.Dispose();
        _history = new HistoryStore(_path);
    }

    [Fact]
    public void ClearedWindowsLog_DoesNotEraseKnownProblems()
    {
        MemoryTest failed = new(Now.AddDays(-1), MemoryTestOutcome.Failed);
        DateTimeOffset[] crashes = [Now.AddDays(-3), Now.AddDays(-2)];
        WheaEvent whea = new(Now.AddDays(-1), 18, IsMemory: true);
        EventHistory.Merge(Empty with { Tests = [failed], Crashes = crashes, WheaEvents = [whea] }, _history);
        Restart();

        var merged = EventHistory.Merge(Empty, _history);

        Assert.Equal([failed], merged.Tests!);
        Assert.Equal(crashes, merged.Crashes!);
        Assert.Equal([whea], merged.WheaEvents!);
        Assert.Equal(
            HealthStatus.Critical,
            MemoryEvaluator.Evaluate(merged, Now, "0.1.0", Config)
                .Single(r => r.Metric == "memory.test.failed").Indicator!.Status);
    }

    [Fact]
    public void RepeatedReads_DoNotDuplicateEvents_ButCloseEventsAreKept()
    {
        // Dos eventos separados por 100 ns, la precisión del registro de Windows.
        WheaEvent[] events = [new(Now, 19), new(Now.AddTicks(1), 19)];
        EventHistory.MergeWhea(events, _history);

        Assert.Equal(events, EventHistory.MergeWhea(events, _history)!);
    }

    [Fact]
    public void CA01_UnreadableLog_IsFailureEvenWithStoredEvents()
    {
        EventHistory.Merge(
            Empty with { Crashes = [Now], WheaEvents = [new(Now, 18)], Tests = [new(Now, MemoryTestOutcome.Passed)] },
            _history);

        var merged = EventHistory.Merge(Empty with { Tests = null, Crashes = null, WheaEvents = null }, _history);

        Assert.Null(merged.Tests);
        Assert.Null(merged.Crashes);
        Assert.Null(merged.WheaEvents);
    }

    [Fact]
    public void Rotation_DeletesOldEventsButKeepsMemoryTests()
    {
        var old = Now.AddDays(-400);
        MemoryTest failed = new(old, MemoryTestOutcome.Failed);
        EventHistory.Merge(
            Empty with { Tests = [failed], Crashes = [old, Now], WheaEvents = [new(old, 18)] }, _history);

        _history.DeleteBefore(Now.AddDays(-90));

        var merged = EventHistory.Merge(Empty, _history);
        Assert.Equal([failed], merged.Tests!);
        Assert.Equal([Now], merged.Crashes!);
        Assert.Empty(merged.WheaEvents!);
    }

    [Fact]
    public void Baseline_SurvivesRestartAndDetectsMissingModule()
    {
        Assert.Equal(TwoModules, EventHistory.Merge(Empty, _history).Baseline!);
        Restart();

        MemoryModule[] one = [TwoModules[0]];
        Assert.Equal(TwoModules, EventHistory.Merge(Empty with { Modules = one }, _history).Baseline!);
        // La referencia no se reduce sola, aunque la lectura se repita.
        Assert.Equal(TwoModules, EventHistory.Merge(Empty with { Modules = one }, _history).Baseline!);
    }

    [Fact]
    public void Baseline_GrowsWithUpgrade_ButNotWithMixedOrFailedReading()
    {
        EventHistory.Merge(Empty, _history);

        Assert.Equal(TwoModules, EventHistory.Merge(Empty with { Modules = null }, _history).Baseline!);
        Assert.Equal(TwoModules, EventHistory.Merge(Empty with { Modules = [] }, _history).Baseline!);
        // Un módulo mayor no oculta que hay uno menos.
        Assert.Equal(
            TwoModules, EventHistory.Merge(Empty with { Modules = [new("DIMM_A", 64)] }, _history).Baseline!);

        MemoryModule[] upgraded = [.. TwoModules, new("DIMM_C", 16)];
        Assert.Equal(upgraded, EventHistory.Merge(Empty with { Modules = upgraded }, _history).Baseline!);
        Assert.Equal(upgraded, EventHistory.Merge(Empty, _history).Baseline!);
    }

    [Fact]
    public void AcceptedBaseline_ReplacesReference()
    {
        EventHistory.Merge(Empty, _history);
        MemoryModule[] one = [TwoModules[0]];

        _history.SaveMemoryBaseline(one);

        Assert.Equal(one, EventHistory.Merge(Empty with { Modules = one }, _history).Baseline!);
        Assert.Throws<ArgumentException>(() => _history.SaveMemoryBaseline([]));
    }

    [Fact]
    public void FirstReadingFailed_HasNoBaseline() =>
        Assert.Null(EventHistory.Merge(Empty with { Modules = null }, _history).Baseline);

    [Fact]
    public void CA01_Watcher_ReportsWhetherSubscriptionStarted()
    {
        Assert.Null(WindowsEventWatcher.TryStart("Proveedor", [1], () => { }, () => { }, "Atalaya-No-Existe"));

        using var watcher = WindowsEventWatcher.TryStart(
            "Microsoft-Windows-WHEA-Logger", [17, 18, 19, 47], () => { }, () => { });
        Assert.NotNull(watcher);
    }
}
