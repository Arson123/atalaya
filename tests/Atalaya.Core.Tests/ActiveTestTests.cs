using System.Text.Json;
using System.Text.Json.Nodes;
using Atalaya.Core;
using Atalaya.Core.Active;

namespace Atalaya.Tests;

/// <summary>Base de las pruebas activas (HU-038, CA-11). Solo pruebas simuladas: nada toca el hardware.</summary>
public sealed class ActiveTestTests : IDisposable
{
    // Sábado 30/06/2029 no importa: se usan fechas concretas con su día de la semana.
    private static readonly DateTimeOffset Saturday0300 = new(2026, 7, 4, 3, 0, 0, TimeSpan.Zero);

    private static readonly MaintenanceWindow SaturdayNight = new(["saturday"], "02:00", "05:00");

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");

    public ActiveTestTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string LockPath => Path.Combine(_directory, "active-test.lock");

    private sealed class FakeConsole(bool interactive, bool confirms) : IActiveTestConsole
    {
        public List<string> Shown { get; } = [];

        public bool IsInteractive => interactive;

        public void Show(string text) => Shown.Add(text);

        public bool Confirm(string question)
        {
            Shown.Add(question);
            return confirms;
        }
    }

    private static ActiveTestDefinition Test(
        string id = "prueba", bool modifiesData = false, Func<CancellationToken, Task<ActiveTestResult>>? run = null,
        List<string>? cancelled = null) =>
        new(id, "Prueba simulada", TimeSpan.FromMinutes(2), "Ralentiza el disco", "Bajo", modifiesData,
            (target, ct) => run?.Invoke(ct) ?? Task.FromResult(new ActiveTestResult(true, "sin errores")),
            (target, _) =>
            {
                cancelled?.Add(target ?? "");
                return Task.CompletedTask;
            });

    private static ActiveTestSettings Enabled(params string[] allowed) => new(true, allowed, SaturdayNight);

    private Task<ActiveTestRecord> Run(
        ActiveTestDefinition test, ActiveTestSettings? settings, FakeConsole console, bool scheduled = false,
        DateTimeOffset? now = null, CancellationToken cancellationToken = default) =>
        ActiveTestRunner.RunAsync(
            new ActiveTestRequest(test.Id, "/dev/sda", "admin", scheduled), [test], settings,
            () => now ?? Saturday0300, TimeZoneInfo.Utc, console, LockPath, cancellationToken);

    [Theory]
    [InlineData("2026-07-04T03:00:00", true)]
    [InlineData("2026-07-04T02:00:00", true)]
    [InlineData("2026-07-04T05:00:00", false)]
    [InlineData("2026-07-03T03:00:00", false)]
    public void Window_UsesDaysAndHours(string local, bool expected) =>
        Assert.Equal(expected, SaturdayNight.Contains(DateTime.Parse(local, System.Globalization.CultureInfo.InvariantCulture)));

    [Theory]
    [InlineData("2026-07-03T23:30:00", true)]
    [InlineData("2026-07-04T01:00:00", true)]
    [InlineData("2026-07-04T23:30:00", false)]
    [InlineData("2026-07-03T22:00:00", false)]
    public void Window_CanCrossMidnight(string local, bool expected) =>
        Assert.Equal(
            expected,
            new MaintenanceWindow(["friday"], "23:00", "03:00")
                .Contains(DateTime.Parse(local, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void Config_IsOptional_AndValidated()
    {
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "atalaya.json")))!.AsObject();
        Assert.Null(AtalayaConfig.Parse(json.ToJsonString()).ActiveTests);

        json["activeTests"] = JsonNode.Parse("""{ "enabled": true, "allowed": ["smart-short"], "maintenanceWindow": { "days": ["saturday"], "start": "02:00", "end": "05:00" } }""");
        Assert.True(AtalayaConfig.Parse(json.ToJsonString()).ActiveTests!.Enabled);

        json["activeTests"] = JsonNode.Parse("""{ "enabled": true, "allowed": [], "maintenanceWindow": { "days": ["sábado"], "start": "02:00", "end": "05:00" } }""");
        Assert.Throws<InvalidDataException>(() => AtalayaConfig.Parse(json.ToJsonString()));
        json["activeTests"] = JsonNode.Parse("""{ "enabled": true, "allowed": [], "maintenanceWindow": { "days": ["saturday"], "start": "25:00", "end": "05:00" } }""");
        Assert.Throws<InvalidDataException>(() => AtalayaConfig.Parse(json.ToJsonString()));
    }

    [Fact]
    public async Task DisabledByDefault_OrNotAllowed_IsRejected()
    {
        var console = new FakeConsole(interactive: true, confirms: true);

        Assert.Equal(ActiveTestOutcome.Rejected, (await Run(Test(), null, console)).Outcome);
        Assert.Equal(ActiveTestOutcome.Rejected, (await Run(Test(), new ActiveTestSettings(false, ["prueba"], SaturdayNight), console)).Outcome);
        var notAllowed = await Run(Test(), Enabled("otra"), console);
        Assert.Equal(ActiveTestOutcome.Rejected, notAllowed.Outcome);
        Assert.Contains("no está permitida", notAllowed.Detail);
    }

    [Fact]
    public async Task Manual_ShowsDurationImpactAndRisk_AndNeedsConfirmation()
    {
        var console = new FakeConsole(interactive: true, confirms: true);

        var record = await Run(Test(), Enabled("prueba"), console);

        Assert.Equal(ActiveTestOutcome.Passed, record.Outcome);
        var shown = string.Join("\n", console.Shown);
        Assert.Contains("2 minutos", shown);
        Assert.Contains("Ralentiza el disco", shown);
        Assert.Contains("Bajo", shown);
        Assert.Equal(("admin", false, "/dev/sda"), (record.RequestedBy, record.Scheduled, record.Target));
        Assert.NotNull(record.Started);
        Assert.NotNull(record.Finished);

        Assert.Equal(ActiveTestOutcome.Rejected, (await Run(Test(), Enabled("prueba"), new FakeConsole(true, confirms: false))).Outcome);
        Assert.Equal(ActiveTestOutcome.Rejected, (await Run(Test(), Enabled("prueba"), new FakeConsole(interactive: false, true))).Outcome);
    }

    [Fact]
    public async Task ManualOutsideTheWindow_WarnsButIsAllowedIfConfirmed()
    {
        var console = new FakeConsole(interactive: true, confirms: true);

        var record = await Run(Test(), Enabled("prueba"), console, now: Saturday0300.AddDays(1));

        Assert.Equal(ActiveTestOutcome.Passed, record.Outcome);
        Assert.Contains(console.Shown, s => s.Contains("fuera de la ventana", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Scheduled_RunsOnlyInsideTheWindow_WithoutAsking()
    {
        var console = new FakeConsole(interactive: false, confirms: false);

        Assert.Equal(ActiveTestOutcome.Passed, (await Run(Test(), Enabled("prueba"), console, scheduled: true)).Outcome);
        var outside = await Run(Test(), Enabled("prueba"), console, scheduled: true, now: Saturday0300.AddHours(5));
        Assert.Equal(ActiveTestOutcome.Skipped, outside.Outcome);
        Assert.Null(outside.Started);
        Assert.Equal(ActiveTestOutcome.Skipped, (await Run(Test(), new ActiveTestSettings(true, ["prueba"], null), console, scheduled: true)).Outcome);
    }

    [Fact]
    public async Task TestsThatModifyData_AreAlwaysRejected()
    {
        var record = await Run(Test(modifiesData: true), Enabled("prueba"), new FakeConsole(true, true));

        Assert.Equal(ActiveTestOutcome.Rejected, record.Outcome);
    }

    [Fact]
    public async Task Manual_ShowsTheRealEstimate_WhenTheTestHasOne()
    {
        var console = new FakeConsole(interactive: true, confirms: true);
        var test = Test() with { Estimate = (_, _) => Task.FromResult<TimeSpan?>(TimeSpan.FromHours(3)) };

        await Run(test, Enabled("prueba"), console);

        Assert.Contains(console.Shown, s => s.Contains("Duración estimada: 3 horas", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OnlyOneTestAtATime()
    {
        var release = new TaskCompletionSource<ActiveTestResult>();
        var first = Run(Test(run: _ => release.Task), Enabled("prueba"), new FakeConsole(true, true));

        var second = await Run(Test(), Enabled("prueba"), new FakeConsole(true, true));
        release.SetResult(new ActiveTestResult(true, "ok"));

        Assert.Equal(ActiveTestOutcome.Rejected, second.Outcome);
        Assert.Contains("otra prueba en curso", second.Detail);
        Assert.Equal(ActiveTestOutcome.Passed, (await first).Outcome);
        Assert.Equal(ActiveTestOutcome.Passed, (await Run(Test(), Enabled("prueba"), new FakeConsole(true, true))).Outcome);
    }

    [Fact]
    public async Task Cancelling_StopsTheTestInTheHardwareToo()
    {
        var cancelled = new List<string>();
        using var cts = new CancellationTokenSource();
        var running = Run(
            Test(run: async ct => { await Task.Delay(Timeout.Infinite, ct); return new(true, ""); }, cancelled: cancelled),
            Enabled("prueba"), new FakeConsole(true, true), cancellationToken: cts.Token);

        cts.Cancel();
        var record = await running;

        Assert.Equal(ActiveTestOutcome.Cancelled, record.Outcome);
        Assert.Equal(["/dev/sda"], cancelled);
    }

    [Fact]
    public async Task FailuresAndErrors_AreRecorded()
    {
        var failed = await Run(Test(run: _ => Task.FromResult(new ActiveTestResult(false, "3 errores de lectura"))), Enabled("prueba"), new FakeConsole(true, true));
        Assert.Equal((ActiveTestOutcome.Failed, "3 errores de lectura"), (failed.Outcome, failed.Detail));

        var error = await Run(Test(run: _ => throw new IOException("el disco no responde")), Enabled("prueba"), new FakeConsole(true, true));
        Assert.Equal(ActiveTestOutcome.Error, error.Outcome);
        Assert.Contains("el disco no responde", error.Detail);
    }

    [Fact]
    public async Task ATestThatRefusesToStart_IsRecordedAsRejected()
    {
        var record = await Run(Test(run: _ => throw new ActiveTestRejectedException("la GPU tiene trabajos")), Enabled("prueba"), new FakeConsole(true, true));

        Assert.Equal((ActiveTestOutcome.Rejected, "la GPU tiene trabajos"), (record.Outcome, record.Detail));
    }

    [Fact]
    public void Log_AppendsOneJsonLinePerRecord()
    {
        var path = Path.Combine(_directory, "active-tests.jsonl");
        var record = new ActiveTestRecord(
            "prueba", "/dev/sda", "admin", false, Saturday0300, Saturday0300, Saturday0300.AddMinutes(2), 120,
            ActiveTestOutcome.Passed, "sin errores");

        ActiveTestLog.Append(path, record);
        ActiveTestLog.Append(path, record with { Outcome = ActiveTestOutcome.Cancelled });

        var lines = File.ReadAllLines(path);
        Assert.Equal(2, lines.Length);
        var first = JsonDocument.Parse(lines[0]).RootElement;
        Assert.Equal("admin", first.GetProperty("requestedBy").GetString());
        Assert.Equal("Passed", first.GetProperty("outcome").GetString());
        Assert.Equal(120, first.GetProperty("durationSeconds").GetDouble());
    }
}
