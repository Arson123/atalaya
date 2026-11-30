using Atalaya.Core;

namespace Atalaya.Tests;

public class CounterGrowthTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset From = Now.AddDays(-30);

    private static CounterSample Sample(double daysAgo, decimal value) => new(Now.AddDays(-daysAgo), value);

    [Fact]
    public void WithoutSecondReading_IsUnknownNotZero()
    {
        Assert.Null(CounterGrowth.Since([], From));
        Assert.Null(CounterGrowth.Since([Sample(0, 5)], From));
    }

    [Fact]
    public void StableCounter_IsZero() =>
        Assert.Equal(0m, CounterGrowth.Since([Sample(1, 5), Sample(0, 5)], From));

    [Fact]
    public void Growth_IsAddedAndStaysInsideWindow() =>
        Assert.Equal(3m, CounterGrowth.Since([Sample(20, 0), Sample(10, 2), Sample(5, 3), Sample(0, 3)], From));

    [Fact]
    public void GrowthBeforeWindow_IsIgnored() =>
        Assert.Equal(0m, CounterGrowth.Since([Sample(50, 0), Sample(40, 9), Sample(0, 9)], From));

    [Fact]
    public void GrowthDetectedInsideWindow_CountsEvenIfPreviousReadingIsOlder() =>
        Assert.Equal(4m, CounterGrowth.Since([Sample(40, 1), Sample(1, 5)], From));

    [Fact]
    public void Reset_NeedsAnotherReading()
    {
        Assert.Null(CounterGrowth.Since([Sample(1, 9), Sample(0, 1)], From));
        Assert.Equal(2m, CounterGrowth.Since([Sample(2, 9), Sample(1, 1), Sample(0, 3)], From));
    }

    [Fact]
    public void Reset_DoesNotHideRecentGrowth() =>
        Assert.Equal(4m, CounterGrowth.Since([Sample(2, 5), Sample(1, 9), Sample(0, 0)], From));

    [Fact]
    public void WithoutReadingsInsideWindow_IsUnknownNotZero() =>
        Assert.Null(CounterGrowth.Since([Sample(50, 5), Sample(40, 5)], From));

    [Fact]
    public void UnorderedReadings_AreSortedByTime() =>
        Assert.Equal(2m, CounterGrowth.Since([Sample(0, 7), Sample(1, 5)], From));

    [Fact]
    public void LargeCounters_KeepPrecision() =>
        Assert.Equal(1m, CounterGrowth.Since(
            [Sample(1, 9_007_199_254_740_992m), Sample(0, 9_007_199_254_740_993m)], From));

    [Fact]
    public void NegativeCounter_IsRejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Sample(0, -1));
}
