using Atalaya.Core;

namespace Atalaya.Tests;

public sealed class LinuxThrottleTests : IDisposable
{
    private const string Boot = "arranque-1";

    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly AtalayaConfig Config = AtalayaConfig.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "atalaya.linux.json")), LinuxRules.RequiredMetrics);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");
    private HistoryStore _history;

    public LinuxThrottleTests()
    {
        Directory.CreateDirectory(_directory);
        _history = Open();
    }

    public void Dispose()
    {
        _history.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private HistoryStore Open() => new(Path.Combine(_directory, "history.db"));

    private Reading Evaluate(double minutes, ThrottleInput? input) =>
        LinuxThrottleEvaluator.Evaluate(input, Now.AddMinutes(minutes), "0.3.0", Config, _history);

    /// <summary>Una sola CPU, con el mismo valor en los dos contadores.</summary>
    private Reading Evaluate(double minutes, int count, string? boot = Boot) =>
        Evaluate(minutes, new ThrottleInput(boot, [new(0, count, count)]));

    private static void AssertUnknown(UnknownReason reason, Reading reading) =>
        Assert.Equal(new Indicator(HealthStatus.Unknown, reason), reading.Indicator);

    private static void AssertMeasured(HealthStatus status, int value, Reading reading) =>
        Assert.Equal((status, value), (reading.Indicator!.Status, reading.Value));

    [Fact]
    public void FirstReading_IsUnknownUntilThereIsAnotherOne()
    {
        AssertUnknown(UnknownReason.AwaitingSecondReading, Evaluate(0, 1000));
        AssertMeasured(HealthStatus.Ok, 0, Evaluate(1, 1000));
    }

    [Fact]
    public void ThreeReadingsWithIncreasesInOneHour_AreWarning()
    {
        Evaluate(0, 10);
        AssertMeasured(HealthStatus.Ok, 1, Evaluate(1, 500));
        AssertMeasured(HealthStatus.Ok, 1, Evaluate(2, 500));
        AssertMeasured(HealthStatus.Ok, 2, Evaluate(3, 501));

        var warning = Evaluate(61, 502);

        AssertMeasured(HealthStatus.Warning, 3, warning);
        Assert.Contains("refrigeración", warning.Explanation);
        Assert.Equal("cpu", warning.Context.Component);
    }

    [Fact]
    public void IncreasesOutsideOneHour_AreNotAddedTogether()
    {
        Evaluate(0, 0);
        Evaluate(1, 1);
        Evaluate(30, 2);

        AssertMeasured(HealthStatus.Ok, 2, Evaluate(61.1, 3));
    }

    [Fact]
    public void Warning_LastsForTheAlertWindow()
    {
        Evaluate(0, 0);
        for (var minute = 1; minute <= 3; minute++)
            Evaluate(minute, minute);

        var window = TimeSpan.FromDays(Config.AlertWindowDays).TotalMinutes;
        AssertMeasured(HealthStatus.Warning, 3, Evaluate(window, 3));
        Assert.Equal(HealthStatus.Ok, Evaluate(window + 4, 3).Indicator!.Status);
    }

    [Fact]
    public void RepeatedPackageCounter_CountsOncePerReading()
    {
        ThrottleInput Input(int count) =>
            new(Boot, [.. Enumerable.Range(0, 16).Select(cpu => new CpuThrottleInput(cpu, count, count))]);

        Evaluate(0, Input(0));

        AssertMeasured(HealthStatus.Ok, 1, Evaluate(1, Input(100)));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    public void EitherCounter_IsEnough(int core, int package)
    {
        Evaluate(0, new ThrottleInput(Boot, [new(0, 0, 0)]));

        AssertMeasured(HealthStatus.Ok, 1, Evaluate(1, new ThrottleInput(Boot, [new(0, core, package)])));
    }

    [Fact]
    public void AtalayaRestart_KeepsTheComparisonAndTheCount()
    {
        Evaluate(0, 0);
        Evaluate(1, 1);
        _history.Dispose();
        _history = Open();

        AssertMeasured(HealthStatus.Ok, 2, Evaluate(2, 2));
    }

    [Fact]
    public void NewBootOrLowerCounter_StartsANewComparison()
    {
        Evaluate(0, 5);
        AssertUnknown(UnknownReason.AwaitingSecondReading, Evaluate(1, 9, "arranque-2"));
        AssertMeasured(HealthStatus.Ok, 0, Evaluate(2, 9, "arranque-2"));

        AssertUnknown(UnknownReason.AwaitingSecondReading, Evaluate(3, 4, "arranque-2"));
        AssertMeasured(HealthStatus.Ok, 1, Evaluate(4, 5, "arranque-2"));
    }

    [Fact]
    public void NewBoot_DoesNotHideAnEarlierWarning()
    {
        Evaluate(0, 0);
        for (var minute = 1; minute <= 3; minute++)
            Evaluate(minute, minute);

        AssertMeasured(HealthStatus.Warning, 3, Evaluate(4, 0, "arranque-2"));
    }

    [Fact]
    public void CpusAreComparedSeparately_AndInactiveOnesAreNotFailures()
    {
        Evaluate(0, new ThrottleInput(Boot, [new(0, 5, 5), new(1, 100, 5)]));
        AssertMeasured(HealthStatus.Ok, 0, Evaluate(1, new ThrottleInput(Boot, [new(0, 5, 5)])));

        // Al volver a activarse, la CPU 1 no se compara con la lectura anterior ni con la de otra CPU.
        AssertMeasured(
            HealthStatus.Ok, 0, Evaluate(2, new ThrottleInput(Boot, [new(0, 5, 5), new(1, 200, 5)])));
    }

    [Fact]
    public void MissingData_IsFailureNotZero()
    {
        AssertUnknown(UnknownReason.ReadFailed, Evaluate(0, null));
        AssertUnknown(UnknownReason.ReadFailed, Evaluate(1, new ThrottleInput(Boot, [])));
        AssertUnknown(UnknownReason.ReadFailed, Evaluate(2, 5, boot: null));
        AssertUnknown(UnknownReason.ReadFailed, Evaluate(3, 5, boot: ""));
        AssertUnknown(UnknownReason.ReadFailed, Evaluate(4, -1));
        AssertUnknown(
            UnknownReason.ReadFailed, Evaluate(5, new ThrottleInput(Boot, [new(0, SourceValue.Failed, 5)])));
    }

    [Fact]
    public void ComputerWithoutCounters_IsNotSupported_ButLosingThemIsFailure()
    {
        var none = new ThrottleInput(Boot, [new(0, SourceValue.NotSupported, SourceValue.NotSupported)]);
        AssertUnknown(UnknownReason.NotSupported, Evaluate(0, none));

        Evaluate(1, 5);
        AssertUnknown(UnknownReason.ReadFailed, Evaluate(2, none));
        // También después de reiniciar el equipo.
        AssertUnknown(UnknownReason.ReadFailed, Evaluate(3, none with { BootId = "arranque-2" }));

        // Deja de esperarlos cuando pasa el periodo del historial.
        var expired = TimeSpan.FromDays(Config.HistoryDays + 1).TotalMinutes;
        AssertUnknown(UnknownReason.NotSupported, Evaluate(expired + 1, none));
    }

    [Fact]
    public void PackageCounterIsOptional_ButLosingItIsFailure()
    {
        var onlyCore = new ThrottleInput(Boot, [new(0, 5, SourceValue.NotSupported)]);
        Evaluate(0, onlyCore);
        AssertMeasured(HealthStatus.Ok, 0, Evaluate(1, onlyCore));

        Evaluate(2, 5);
        for (var minute = 3; minute <= 5; minute++)
            AssertUnknown(UnknownReason.ReadFailed, Evaluate(minute, onlyCore));
    }

    [Fact]
    public void PartialFailure_DoesNotHideAWarning()
    {
        Evaluate(0, 0);
        for (var minute = 1; minute <= 2; minute++)
            Evaluate(minute, minute);

        AssertMeasured(
            HealthStatus.Warning, 3, Evaluate(3, new ThrottleInput(Boot, [new(0, 3, SourceValue.Failed)])));
    }

    [Fact]
    public void Limit_IsConfigurable()
    {
        var thresholds = new Dictionary<string, Threshold>(Config.Thresholds)
        {
            [LinuxThrottleEvaluator.Metric] = new(ThresholdOperator.AtLeast, Warning: 1),
        };
        var config = Config with { Thresholds = thresholds };
        Evaluate(0, 0);

        AssertMeasured(
            HealthStatus.Warning, 1,
            LinuxThrottleEvaluator.Evaluate(
                new ThrottleInput(Boot, [new(0, 1, 1)]), Now.AddMinutes(1), "0.3.0", config, _history));
    }
}
