using System.Globalization;
using Atalaya.Core.Active;

namespace Atalaya.Tests;

/// <summary>Programación de los autotests SMART (HU-039): semanal y mensual, solo dentro de la ventana.</summary>
public sealed class ScheduledTestsTests : IDisposable
{
    // Sábado 04/07/2026, 03:00 UTC, dentro de la ventana de los sábados de 02:00 a 05:00.
    private static readonly DateTimeOffset Now = new(2026, 7, 4, 3, 0, 0, TimeSpan.Zero);

    private static readonly ActiveTestSettings Settings =
        new(true, ["smart.short", "smart.long"], new MaintenanceWindow(["saturday"], "02:00", "05:00"));

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");

    private readonly List<string> _ran = [];

    private readonly List<string> _cancelled = [];

    public ScheduledTestsTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private ActiveTestDefinition Test(string id, TimeSpan? estimate = null, bool hangs = false) =>
        new(id, "Prueba simulada", TimeSpan.FromMinutes(10), "Ninguno", "Bajo", false,
            async (target, ct) =>
            {
                _ran.Add(id);
                if (hangs)
                    await Task.Delay(Timeout.Infinite, ct);
                return new ActiveTestResult(true, "correcto");
            },
            (target, _) =>
            {
                _cancelled.Add(id);
                return Task.CompletedTask;
            },
            Estimate: (_, _) => Task.FromResult<TimeSpan?>(estimate ?? TimeSpan.FromMinutes(2)));

    private IReadOnlyList<ActiveTestDefinition> Catalog => [Test("smart.short"), Test("smart.long")];

    private static ActiveTestRecord Attempt(string test, double daysAgo, ActiveTestOutcome outcome = ActiveTestOutcome.Passed)
    {
        var when = Now.AddDays(-daysAgo);
        return new(test, null, "programada", true, when, when, when.AddMinutes(2), 120, outcome, "");
    }

    private Task<ActiveTestRecord?> Run(
        IReadOnlyList<ActiveTestRecord>? history, ActiveTestSettings? settings = null, bool? onAcPower = true,
        DateTimeOffset? now = null, IReadOnlyList<ActiveTestDefinition>? catalog = null) =>
        ScheduledTests.RunAsync(
            catalog ?? Catalog, settings ?? Settings, history, onAcPower, () => now ?? Now, TimeZoneInfo.Utc,
            Path.Combine(_directory, "active-test.lock"), CancellationToken.None);

    [Fact]
    public async Task Disabled_OutsideTheWindow_OrOnBattery_DoesNothing()
    {
        Assert.Null(await Run([], settings: Settings with { Enabled = false }));
        Assert.Null(await Run([], now: Now.AddHours(3)));
        Assert.Null(await Run([], now: Now.AddDays(1)));
        Assert.Null(await Run([], onAcPower: false));
        Assert.Empty(_ran);

        // Si no se sabe (un equipo sin batería), se ejecuta.
        Assert.NotNull(await Run([], onAcPower: null));
    }

    [Theory]
    [InlineData(null, null, "smart.long")]
    [InlineData(10.0, null, "smart.short")]
    [InlineData(10.0, 8.0, "smart.short")]
    [InlineData(10.0, 3.0, null)]
    [InlineData(31.0, 1.0, "smart.long")]
    [InlineData(2.0, null, null)]
    public async Task TheLongIsMonthly_TheShortWeekly_AndTheLongCountsAsAShort(
        double? longDaysAgo, double? shortDaysAgo, string? expected)
    {
        List<ActiveTestRecord> history = [];
        if (longDaysAgo is { } l)
            history.Add(Attempt("smart.long", l));
        if (shortDaysAgo is { } s)
            history.Add(Attempt("smart.short", s));

        var record = await Run(history);

        Assert.Equal(expected, record?.Test);
        Assert.Equal(expected is null ? [] : [expected], _ran);
        if (record is not null)
            Assert.Equal(("programada", true, ActiveTestOutcome.Passed), (record.RequestedBy, record.Scheduled, record.Outcome));
    }

    [Fact]
    public async Task FailuresAndErrorsCountAsAttempts_CancelledOrSkippedDoNot()
    {
        Assert.Null(await Run([Attempt("smart.long", 1, ActiveTestOutcome.Failed), Attempt("smart.short", 1, ActiveTestOutcome.Error)]));
        Assert.Equal(
            "smart.long",
            (await Run([Attempt("smart.long", 1, ActiveTestOutcome.Cancelled), Attempt("smart.long", 1, ActiveTestOutcome.Skipped)]))?.Test);
    }

    [Fact]
    public async Task AnUnreadableLog_MeansTheTestIsDue() =>
        Assert.Equal("smart.long", (await Run(history: null))?.Test);

    [Fact]
    public async Task OnlyAllowedTests_AreScheduled() =>
        Assert.Equal("smart.short", (await Run([], settings: Settings with { Allowed = ["smart.short"] }))?.Test);

    [Fact]
    public async Task ATestThatDoesNotFitInTheWindow_IsSkipped()
    {
        var record = await Run([], catalog: [Test("smart.long", estimate: TimeSpan.FromHours(3))]);

        Assert.Equal(ActiveTestOutcome.Skipped, record?.Outcome);
        Assert.Contains("no cabe en la ventana", record!.Detail);
        Assert.Empty(_ran);
    }

    [Fact]
    public async Task TheEndOfTheWindow_CancelsTheTest()
    {
        var almostFive = new DateTimeOffset(2026, 7, 4, 4, 59, 59, 900, TimeSpan.Zero);

        var record = await Run(
            [], now: almostFive,
            catalog: [Test("smart.long", estimate: TimeSpan.Zero, hangs: true)]);

        Assert.Equal(ActiveTestOutcome.Cancelled, record?.Outcome);
        Assert.Contains("terminó la ventana", record!.Detail);
        Assert.Equal(["smart.long"], _cancelled);
    }

    [Fact]
    public async Task TheCommand_WritesNothing_WhenDisabledOrNothingIsDue()
    {
        var log = Path.Combine(_directory, "active-tests.jsonl");
        var lockPath = Path.Combine(_directory, "active-test.lock");
        // Una ventana de un minuto que ya pasó hoy: nunca coincide con ahora salvo a esa hora exacta.
        var past = DateTime.Now.AddHours(-2);
        var closed = Settings with
        {
            MaintenanceWindow = new([past.DayOfWeek.ToString()], past.ToString("HH:mm"), past.AddMinutes(1).ToString("HH:mm")),
        };

        Assert.Equal(0, await ActiveTestCommand.RunScheduledAsync(Catalog, Settings with { Enabled = false }, true, log, lockPath));
        Assert.Equal(0, await ActiveTestCommand.RunScheduledAsync(Catalog, closed, true, log, lockPath));

        Assert.False(File.Exists(log));
        Assert.Empty(_ran);
    }

    [Theory]
    [InlineData("2026-07-04T03:00:00", "2026-07-04T05:00:00")]
    [InlineData("2026-07-03T23:30:00", null)]
    public void EndOf_GivesWhenTheCurrentWindowEnds(string local, string? expected) =>
        Assert.Equal(Parse(expected), new MaintenanceWindow(["saturday"], "02:00", "05:00").EndOf(Parse(local)!.Value));

    [Theory]
    [InlineData("2026-07-03T23:30:00", "2026-07-04T03:00:00")]
    [InlineData("2026-07-04T01:00:00", "2026-07-04T03:00:00")]
    [InlineData("2026-07-04T04:00:00", null)]
    public void EndOf_WorksAcrossMidnight(string local, string? expected) =>
        Assert.Equal(Parse(expected), new MaintenanceWindow(["friday"], "23:00", "03:00").EndOf(Parse(local)!.Value));

    [Fact]
    public void TheLog_CanBeReadBack_AndAnUnreadableLogIsNull()
    {
        var path = Path.Combine(_directory, "active-tests.jsonl");
        Assert.Equal([], ActiveTestLog.Read(path));

        ActiveTestLog.Append(path, Attempt("smart.short", 1));
        Assert.Equal(Attempt("smart.short", 1), ActiveTestLog.Read(path)!.Single());

        File.AppendAllText(path, "no es json\n");
        Assert.Null(ActiveTestLog.Read(path));
    }

    private static DateTime? Parse(string? text) =>
        text is null ? null : DateTime.Parse(text, CultureInfo.InvariantCulture);
}
