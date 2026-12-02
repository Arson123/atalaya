using Atalaya.Core;

namespace Atalaya.Tests;

public sealed class MachineCheckTests : IDisposable
{
    private const string Invocation = "invocacion-1";

    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly AtalayaConfig Config = AtalayaConfig.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "atalaya.linux.json")), LinuxRules.RequiredMetrics);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");
    private HistoryStore _history;

    public MachineCheckTests()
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

    private static RasdaemonInput Listening(params MachineCheckEvent[] events) => new(Invocation, true, events);

    private static MachineCheckEvent Event(double minutes, MachineCheckKind kind) => new(Now.AddMinutes(minutes), kind);

    private IReadOnlyList<Reading> Evaluate(double minutes, RasdaemonInput? input) =>
        MachineCheckEvaluator.Evaluate(input, Now.AddMinutes(minutes), "0.3.0", Config, _history);

    private static Reading Single(IEnumerable<Reading> readings, string metric) =>
        Assert.Single(readings, r => r.Metric == metric);

    private static HealthStatus Cpu(IEnumerable<Reading> readings) =>
        Rollup.Component([.. readings.Select(r => r.Indicator).OfType<Indicator>()]).Status;

    [Fact]
    public void WithoutErrors_IsOk()
    {
        var readings = Evaluate(0, Listening());

        Assert.Equal(HealthStatus.Ok, Cpu(readings));
        Assert.Equal(0, Single(readings, "cpu.mce.uncorrected").Value);
        Assert.Equal(0, Single(readings, "cpu.mce.corrected_1h").Value);
        Assert.All(readings, r => Assert.Equal("rasdaemon", r.Context.DataSource));
    }

    [Fact]
    public void Uncorrected_IsCriticalForTheAlertWindow_EvenAfterRestartOrIfTheLogIsDeleted()
    {
        var reading = Single(Evaluate(0, Listening(Event(-1, MachineCheckKind.Uncorrected))), "cpu.mce.uncorrected");
        Assert.Equal((HealthStatus.Critical, 1m), (reading.Indicator!.Status, reading.Value));
        Assert.Contains("RAM", reading.Explanation);
        Assert.Contains("Memtest86+", reading.Explanation);

        _history.Dispose();
        _history = Open();
        var window = TimeSpan.FromDays(Config.AlertWindowDays).TotalMinutes;
        Assert.Equal(
            HealthStatus.Critical, Single(Evaluate(window - 2, Listening()), "cpu.mce.uncorrected").Indicator!.Status);
        Assert.Equal(HealthStatus.Ok, Single(Evaluate(window, Listening()), "cpu.mce.uncorrected").Indicator!.Status);
    }

    [Theory]
    [InlineData(4, HealthStatus.Ok)]
    [InlineData(5, HealthStatus.Warning)]
    public void CorrectedBurstInOneHour_IsWarning(int count, HealthStatus expected)
    {
        var events = Enumerable.Range(0, count).Select(i => Event(-i * 14.9, MachineCheckKind.Corrected)).ToArray();

        var reading = Single(Evaluate(0, Listening(events)), "cpu.mce.corrected_1h");

        Assert.Equal((expected, (decimal)count), (reading.Indicator!.Status, reading.Value));
    }

    [Fact]
    public void RepeatedEvents_CountOnce()
    {
        var error = Event(-1, MachineCheckKind.Corrected);
        Evaluate(0, Listening(error, error));

        Assert.Equal(1, Single(Evaluate(1, Listening(error)), "cpu.mce.corrected_1h").Value);
    }

    [Fact]
    public void UnreadableError_IsUnknown_ButDoesNotHideOthers()
    {
        var readings = Evaluate(
            0, Listening(Event(-2, MachineCheckKind.Unreadable), Event(-1, MachineCheckKind.Uncorrected)));

        Assert.Equal(UnknownReason.ReadFailed, Single(readings, "cpu.mce.unreadable").Indicator!.Reason);
        Assert.Equal(HealthStatus.Critical, Cpu(readings));

        var window = TimeSpan.FromDays(Config.AlertWindowDays).TotalMinutes;
        Assert.DoesNotContain(Evaluate(window, Listening()), r => r.Metric == "cpu.mce.unreadable");
    }

    [Fact]
    public void CA01_InactiveOrUnconfirmedRasdaemon_IsFailure()
    {
        foreach (var input in new RasdaemonInput?[]
        {
            null,
            new(null, null, []),
            new(Invocation, false, []),
            new(Invocation, null, []),
            new(Invocation, true, null),
        })
        {
            var readings = Evaluate(0, input);
            Assert.Equal(UnknownReason.ReadFailed, Single(readings, "cpu.mce.read").Indicator!.Reason);
            Assert.Equal(HealthStatus.Unknown, Cpu(readings));
        }
    }

    [Fact]
    public void Confirmation_IsKeptIfTheLogLosesItButNotForANewStart()
    {
        Evaluate(0, Listening());
        _history.Dispose();
        _history = Open();

        Assert.DoesNotContain(Evaluate(1, new(Invocation, null, [])), r => r.Metric == "cpu.mce.read");
        Assert.Contains(Evaluate(2, new("invocacion-2", null, [])), r => r.Metric == "cpu.mce.read");
        // Un fallo posterior en el mismo arranque no se ignora.
        Assert.Contains(Evaluate(3, new(Invocation, false, [])), r => r.Metric == "cpu.mce.read");
    }

    [Fact]
    public void ReadFailure_DoesNotHideSavedErrors()
    {
        Evaluate(0, Listening(Event(-1, MachineCheckKind.Uncorrected)));

        var readings = Evaluate(1, new(Invocation, true, null));

        Assert.Equal(HealthStatus.Critical, Single(readings, "cpu.mce.uncorrected").Indicator!.Status);
        Assert.Equal(HealthStatus.Critical, Cpu(readings));
    }

    [Fact]
    public void Input_SurvivesTheTripBetweenProcesses()
    {
        var input = Listening(Event(-1, MachineCheckKind.Uncorrected));

        var parsed = PluginOutput.Parse<RasdaemonInput>(PluginOutput.ToJson(input))!.Value!;

        Assert.Equal((input.InvocationId, input.ConfirmsMce), (parsed.InvocationId, parsed.ConfirmsMce));
        Assert.Equal(input.Events, parsed.Events);
    }
}
