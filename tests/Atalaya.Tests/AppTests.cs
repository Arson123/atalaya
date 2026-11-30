using Atalaya.App;
using Atalaya.Core;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;

namespace Atalaya.Tests;

public sealed class AppTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private readonly string _file = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}.txt");

    public void Dispose() => File.Delete(_file);

    private static ReadingContext Context(string component) =>
        new(component, "ID-PRUEBA", "MODELO", "fuente", Now, "0.1.0");

    private static Reading Value(string component, decimal value = 0) => Reading.Measured(
        Context(component), $"{component}.m", value, "u", null, new(ThresholdOperator.Above, Warning: 0, Critical: 10));

    private static SnapshotAlert Alert(long id, HealthStatus severity = HealthStatus.Warning, string text = "motivo") =>
        new(id, Now, "memory", "memory", "m", severity, text);

    private static MachineSnapshot Snapshot(decimal memory = 0, params SnapshotAlert[] alerts) => MachineSnapshot.Create(
        [
            Value("disk"), Value("cpu"), Value("memory", memory),
            Reading.Unknown(Context("sensors"), "sensors.fans", UnknownReason.NoReader),
            Reading.Information(Context("network"), "network.connected", 0, null),
        ],
        false, Now, "0.1.0", alerts);

    private static DisplayState State(MachineSnapshot? snapshot, double ageSeconds = 20) =>
        DisplayState.Create(snapshot, Now.AddSeconds(ageSeconds));

    private static DisplayComponent Component(DisplayState state, string name) =>
        state.Components.Single(c => c.Name == name);

    [Fact]
    public void HealthyMachine_ShowsStatusCoverageAgeAndLimitations()
    {
        var state = State(Snapshot());

        Assert.Equal("OK", state.StatusText);
        Assert.Equal("3 de 4", state.Coverage);
        Assert.Equal("hace 20 s", state.Age);
        Assert.Null(state.Message);
        Assert.Equal("Sin vigilancia: Sensores", state.Unmonitored);
        Assert.Equal("UNKNOWN", Component(state, "Sensores").StatusText);
        Assert.Equal("Sin evaluar", Component(state, "Red").StatusText);
    }

    [Fact]
    public void Problem_ShowsReasonAndEveryDetail()
    {
        var memory = Component(State(Snapshot(memory: 3)), "RAM");

        Assert.Equal("WARNING", memory.StatusText);
        Assert.Contains("memory.m = 3 u", memory.Reason);
        var detail = Assert.Single(memory.Details);
        foreach (var text in new[] { "memory.m", "WARNING", "3 u", "> 0 / > 10", "fuente", "MODELO", "motivo" })
            Assert.Contains(text, detail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(Now.ToLocalTime().ToString("g"), detail);
    }

    [Fact]
    public void MostSeriousReason_IsShownFirst()
    {
        var snapshot = MachineSnapshot.Create(
            [
                Value("disk"), Value("cpu"),
                Reading.Unknown(Context("memory"), "desconocida", UnknownReason.ReadFailed),
                Value("memory", 11),
            ],
            false, Now, "0.1.0");

        Assert.Contains("memory.m = 11", Component(State(snapshot), "RAM").Reason);
    }

    [Fact]
    public void Components_WithProblemsAreFirstAndLimitationsAreLast()
    {
        string[] Names(params Reading[] readings) =>
        [
            .. State(MachineSnapshot.Create(
                [
                    Reading.Unknown(Context("sensors"), "sensors.fans", UnknownReason.NoReader),
                    Reading.Information(Context("network"), "network.connected", 0, null),
                    .. readings,
                ],
                false, Now, "0.1.0")).Components.Select(c => c.Name),
        ];

        // Sin problemas, el orden siempre es el mismo.
        Assert.Equal(
            ["Discos", "CPU", "RAM", "Sensores", "Red"], Names(Value("memory"), Value("cpu"), Value("disk")));
        Assert.Equal(
            ["Discos", "RAM", "CPU", "Sensores", "Red"],
            Names(
                Reading.Unknown(Context("cpu"), "cpu.m", UnknownReason.ReadFailed),
                Value("memory", 1),
                Value("disk", 11)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(181)]
    [InlineData(-61)]
    public void WithoutRecentData_NothingIsShownAsOk(int? ageSeconds)
    {
        var state = ageSeconds is { } age ? State(Snapshot(), age) : State(null);

        Assert.Equal(HealthStatus.Unknown, state.Status);
        Assert.Equal("UNKNOWN", state.StatusText);
        Assert.Empty(state.Components);
        Assert.Equal("sin datos", state.Coverage);
        Assert.Contains("servicio", state.Message);
    }

    [Theory]
    [InlineData(-5, "hace 0 s")]
    [InlineData(59, "hace 59 s")]
    [InlineData(125, "hace 2 min")]
    public void Age_IsReadable(int seconds, string expected) => Assert.Equal(expected, State(Snapshot(), seconds).Age);

    [Fact]
    public void Alerts_ShowNewestFirst()
    {
        var alerts = State(Snapshot(0, Alert(1, text: "primera"), Alert(2, text: "segunda"))).Alerts;

        Assert.Contains("segunda", alerts[0]);
        Assert.Contains("WARNING", alerts[0]);
        Assert.Contains("RAM", alerts[0]);
        Assert.Contains("primera", alerts[1]);
    }

    [Fact]
    public void AlertInbox_ForgetsNothingUntilShownAndDoesNotRepeatAfterRestart()
    {
        SnapshotAlert[] alerts = [Alert(1), Alert(2)];
        var inbox = new AlertInbox(_file);
        Assert.Equal(alerts, inbox.Pending(alerts));
        // Windows no aceptó el aviso, así que sigue pendiente.
        Assert.Equal(alerts, inbox.Pending(alerts));

        inbox.MarkShown(alerts);

        Assert.Empty(inbox.Pending(alerts));
        Assert.Empty(new AlertInbox(_file).Pending(alerts));
        Assert.Equal([Alert(3)], new AlertInbox(_file).Pending([.. alerts, Alert(3)]));
    }

    [Fact]
    public void AlertInbox_HandlesResetHistoryAndInvalidFile()
    {
        var inbox = new AlertInbox(_file);
        inbox.MarkShown([Alert(50)]);
        // El historial del servicio empezó de nuevo.
        Assert.Equal([Alert(1)], inbox.Pending([Alert(1)]));
        Assert.Empty(inbox.Pending([]));

        File.WriteAllText(_file, "dañado");
        Assert.Equal([Alert(1)], new AlertInbox(_file).Pending([Alert(1)]));
    }

    [Fact]
    public void Notification_SummarizesAlertsWithTheWorstFirstAndFitsWindowsLimits()
    {
        Assert.Equal(("Atalaya: WARNING en RAM", "motivo"), NotificationText.Create([Alert(1)]));

        var (title, text) = NotificationText.Create(
            [Alert(1), Alert(2, HealthStatus.Critical, new string('x', 400)), Alert(3, HealthStatus.Unknown)]);
        Assert.Equal("Atalaya: 3 avisos nuevos", title);
        Assert.StartsWith("CRITICAL en RAM: xxx", text);
        Assert.Equal(NotificationText.MaxText, text.Length);
        Assert.EndsWith("…", text);
    }

    [Fact]
    public async Task Window_ShowsDataToScreenReadersAndNeverKeepsOldOk()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));
        await session.Dispatch(() =>
        {
            var window = new MainWindow();
            window.Show();
            List<string?> Texts() => [.. window.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text)];

            window.Update(State(Snapshot(memory: 3)));
            Assert.Contains(Texts(), t => t == "Equipo: WARNING");
            Assert.Contains(Texts(), t => t == "Cobertura: 3 de 4");
            Assert.Contains(Texts(), t => t?.Contains("no predice todas las fallas") == true);
            Assert.Contains(Texts(), t => t?.Contains("187 y 188") == true);
            Assert.Contains(Texts(), t => t?.Contains("percentage_used") == true);
            Assert.Contains(Texts(), t => t?.Contains("macOS") == true);

            var status = window.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Text == "Equipo: WARNING");
            Assert.Equal(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(status));

            var list = window.ComponentList;
            Assert.Equal("Componentes", AutomationProperties.GetName(list));
            Assert.Equal(5, list.ItemCount);
            var items = list.Items.Cast<ListBoxItem>().ToList();
            Assert.All(items, i => Assert.True(i.Focusable));
            Assert.Contains(items, i => AutomationProperties.GetName(i)?.StartsWith("RAM: WARNING") == true);

            // Se puede recorrer con el teclado. Antes, Avalonia debe terminar de mostrar la lista.
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, list.SelectedIndex);
            Assert.True(items[0].Focus());
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            Assert.Equal(1, list.SelectedIndex);

            // La selección se mantiene al actualizar los datos.
            list.SelectedIndex = 2;
            window.Update(State(Snapshot(memory: 4)));
            Assert.Equal(2, list.SelectedIndex);
            Assert.Contains(Texts(), t => t?.Contains("4 u") == true);

            window.Update(State(null));
            Assert.Contains(Texts(), t => t == "Equipo: UNKNOWN");
            Assert.Equal(0, list.ItemCount);
            Assert.DoesNotContain(Texts(), t => t?.Contains("4 u") == true);
            window.CloseForExit();
        }, CancellationToken.None);
    }

    [Fact]
    public async Task ClosingWindow_OnlyHidesIt_ButExitClosesIt()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));
        await session.Dispatch(() =>
        {
            var window = new MainWindow();
            var closed = false;
            window.Closed += (_, _) => closed = true;
            window.Show();

            window.Close();
            Assert.False(window.IsVisible);
            Assert.False(closed);

            window.Show();
            Assert.True(window.IsVisible);

            window.CloseForExit();
            Assert.True(closed);
        }, CancellationToken.None);
    }

    [Theory]
    [InlineData(WindowCloseReason.WindowClosing, true)]
    [InlineData(WindowCloseReason.OSShutdown, false)]
    [InlineData(WindowCloseReason.ApplicationShutdown, false)]
    public void WindowsShutdown_IsNeverBlocked(WindowCloseReason reason, bool hides) =>
        Assert.Equal(hides, MainWindow.ShouldHide(reason));
}
