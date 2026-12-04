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

    private static MachineSnapshot Machine(params Reading[] readings) => MachineSnapshot.Create(
        [
            .. readings,
            Reading.Unknown(Context("sensors"), "sensors.fans", UnknownReason.NoReader),
            Reading.Information(Context("network"), "network.connected", 0, null),
        ],
        false, Now, "0.1.0");

    [Fact]
    public void HealthyMachine_ShowsStatusCoverageAgeAndLimitations()
    {
        var state = State(Snapshot());

        Assert.Equal("Bien", state.StatusText);
        Assert.Equal("Todo bien", state.Headline);
        Assert.Null(state.Subline);
        Assert.Equal("3 de 4 datos leídos", state.Coverage);
        Assert.Equal("hace 20 s", state.Age);
        Assert.Null(state.Message);
        Assert.Equal("Sin vigilancia: Sensores", state.Unmonitored);
        Assert.Equal("Sin vigilancia", Component(state, "Sensores").StatusText);
        Assert.True(Component(state, "Sensores").IsUnmonitored);
        Assert.Equal("Informativo", Component(state, "Red").StatusText);
        Assert.Equal("1 de 1 datos leídos", Component(state, "RAM").Coverage);
    }

    [Fact]
    public void Headline_DescribesTheStateInPlainWords()
    {
        Assert.Equal("Revisa la RAM", State(Machine(Value("disk"), Value("cpu"), Value("memory", 3))).Headline);
        Assert.Equal(
            "Revisa 2 componentes: CPU y RAM",
            State(Machine(Value("disk"), Value("cpu", 3), Value("memory", 3))).Headline);
        Assert.Equal(
            "Problema grave en Discos",
            State(Machine(Value("disk", 11), Value("cpu"), Value("memory", 3))).Headline);
        Assert.Equal(
            "Problema grave en Discos y RAM",
            State(Machine(Value("disk", 11), Value("cpu"), Value("memory", 11))).Headline);
        Assert.Equal(
            "Atalaya no puede confirmar el estado",
            State(Machine(Value("disk"), Reading.Unknown(Context("cpu"), "cpu.m", UnknownReason.ReadFailed), Value("memory"))).Headline);
        Assert.Equal("Sin datos del servicio", State(null).Headline);
    }

    [Fact]
    public void Subline_CountsComponentsThatNeedAttention()
    {
        Assert.Equal(
            "1 componente necesita atención",
            State(Machine(Value("disk"), Value("cpu"), Value("memory", 3))).Subline);
        Assert.Equal(
            "2 componentes necesitan atención",
            State(Machine(Value("disk", 11), Reading.Unknown(Context("cpu"), "cpu.m", UnknownReason.ReadFailed), Value("memory"))).Subline);
    }

    [Fact]
    public void Problem_ShowsPlainTitleValueModelAndNote()
    {
        var reading = Reading.Measured(
            Context("memory"), "memory.crashes", 4, "pantallazos", null, new(ThresholdOperator.AtLeast, Warning: 2, Critical: null),
            "no demuestran que falle la RAM; se recomienda el diagnóstico de memoria");
        var memory = Component(State(Machine(Value("disk"), Value("cpu"), reading)), "RAM");

        Assert.Equal("Atención", memory.StatusText);
        var problem = Assert.Single(memory.Problems);
        Assert.Equal("Pantallazos recientes", problem.Title);
        Assert.Equal("MODELO", problem.Model);
        Assert.Equal("4 pantallazos", problem.Value);
        Assert.Equal("2 o más", problem.Limit);
        Assert.Equal("Atención", problem.StatusText);
        Assert.Equal("No demuestran que falle la RAM. Se recomienda el diagnóstico de memoria.", problem.Note);
        Assert.Equal("Pantallazos recientes: 4 pantallazos", memory.Summary);
    }

    [Fact]
    public void UnknownProblem_ExplainsTheCauseInPlainWords()
    {
        var cpu = Component(State(Machine(Value("disk"), Reading.Unknown(Context("cpu"), "cpu.m", UnknownReason.ReadFailed))), "CPU");

        var problem = Assert.Single(cpu.Problems);
        Assert.Equal("Sin datos", problem.StatusText);
        Assert.Equal("No se pudo leer.", problem.Note);
        Assert.Equal("cpu.m: sin datos", cpu.Summary);
    }

    [Fact]
    public void TwoDisksWithTheSameProblem_AreTwoCardsWithTheirModel()
    {
        var other = new ReadingContext("disk", "ID-OTRO", "OTRO", "fuente", Now, "0.1.0");
        var disks = Component(State(Machine(
            Value("disk", 3),
            Reading.Measured(other, "disk.m", 3, "u", null, new(ThresholdOperator.Above, Warning: 0, Critical: 10)))), "Discos");

        Assert.Equal(["MODELO", "OTRO"], disks.Problems.Select(p => p.Model).Order());
    }

    [Theory]
    [InlineData("> 0 / > 10", "más de 0 · más de 10")]
    [InlineData("< 20", "menos de 20")]
    [InlineData("<= 1.5", "1,5 o menos")]
    [InlineData("extraño", "extraño")]
    public void Limit_IsInPlainWords(string limit, string expected)
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new("es-ES");
        try
        {
            Assert.Equal(expected, DisplayState.PlainLimit(limit));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void TechnicalDetail_HasEveryField()
    {
        var memory = Component(State(Snapshot(memory: 3)), "RAM");

        var detail = Assert.Single(memory.Details);
        Assert.Equal("memory.m", detail.Metric);
        Assert.Equal("Warning", detail.Status);
        Assert.Equal("3 u", detail.Value);
        Assert.Contains("> 0 / > 10", detail.Limit);
        Assert.Equal("MODELO", detail.Model);
        Assert.Equal("fuente", detail.Source);
        Assert.Equal(Now.ToLocalTime().ToString("g"), detail.Date);
        Assert.Contains("memory.m = 3 u", detail.Reason);
    }

    [Fact]
    public void OkReadings_AreGroupedNotListed()
    {
        var memory = Component(State(Machine(
            Value("disk"), Value("memory", 3),
            Reading.Measured(Context("memory"), "memory.otra", 0, null, null, new(ThresholdOperator.Above, Warning: 0, Critical: 10)))), "RAM");

        Assert.Single(memory.Problems);
        Assert.Equal(1, memory.OkCount);
        Assert.Equal(2, memory.Details.Count);
        Assert.Equal("Sin problemas en los datos leídos.", Component(State(Snapshot()), "Discos").Summary);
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

        var memory = Component(State(snapshot), "RAM");
        Assert.Equal(["memory.m", "desconocida"], memory.Problems.Select(p => p.Title));
        Assert.StartsWith("memory.m: 11 u", memory.Summary);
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
        Assert.Equal("Sin datos", state.StatusText);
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
        Assert.Contains("Atención en RAM", alerts[0]);
        Assert.Contains("primera", alerts[1]);
    }

    [Theory]
    [InlineData(HealthStatus.Ok)]
    [InlineData(HealthStatus.Warning)]
    [InlineData(HealthStatus.Critical)]
    [InlineData(HealthStatus.Unknown)]
    [InlineData(null)]
    public void StatusColors_HaveEnoughContrastInBothThemes(HealthStatus? status)
    {
        static double Luminance(Avalonia.Media.Color c)
        {
            static double Channel(byte v) => v / 255.0 is var x && x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
            return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        }

        static double Contrast(Avalonia.Media.IBrush a, Avalonia.Media.IBrush b)
        {
            var (x, y) = (Luminance(((Avalonia.Media.ISolidColorBrush)a).Color), Luminance(((Avalonia.Media.ISolidColorBrush)b).Color));
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        // WCAG AA para texto normal; los fondos de Fluent son blanco y casi negro.
        var white = Avalonia.Media.Brushes.White;
        var darkWindow = Avalonia.Media.Brush.Parse("#1C1C1C");
        Assert.True(Contrast(white, StatusColors.Badge(status)) >= 4.5, "blanco sobre la insignia");
        Assert.True(Contrast(StatusColors.Accent(status, dark: false), StatusColors.Soft(status, dark: false)) >= 4.5, "claro: tarjeta");
        Assert.True(Contrast(StatusColors.Accent(status, dark: false), white) >= 4.5, "claro: ventana");
        Assert.True(Contrast(StatusColors.Accent(status, dark: true), StatusColors.Soft(status, dark: true)) >= 4.5, "oscuro: tarjeta");
        Assert.True(Contrast(StatusColors.Accent(status, dark: true), darkWindow) >= 4.5, "oscuro: ventana");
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
        Assert.Equal(("Atalaya: atención en RAM", "motivo"), NotificationText.Create([Alert(1)]));

        var (title, text) = NotificationText.Create(
            [Alert(1), Alert(2, HealthStatus.Critical, new string('x', 400)), Alert(3, HealthStatus.Unknown)]);
        Assert.Equal("Atalaya: 3 avisos nuevos", title);
        Assert.StartsWith("Grave en RAM: xxx", text);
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
            List<string?> Texts() => [.. window.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text)];
            List<string?> AllTexts() => [.. window.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text)];

            window.Update(State(Snapshot(memory: 3)));
            Assert.Contains(Texts(), t => t == "Revisa la RAM");
            Assert.Contains(Texts(), t => t?.Contains("3 de 4 datos leídos") == true);
            Assert.Contains(Texts(), t => t?.Contains("no predice todas las fallas") == true);
            Assert.Contains(AllTexts(), t => t?.Contains("187 y 188") == true);
            Assert.Contains(AllTexts(), t => t?.Contains("percentage_used") == true);
            Assert.Contains(AllTexts(), t => t?.Contains("macOS") == true);

            // La marca: el nombre se lee, el dibujo del logo es decorativo y el lector de pantalla lo salta.
            Assert.Contains(Texts(), t => t == "Atalaya");
            Assert.NotNull(window.Icon);
            var logo = window.GetLogicalDescendants().OfType<Image>().Single(i => i.Source is Avalonia.Media.DrawingImage);
            Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(logo));

            var headline = window.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Text == "Revisa la RAM");
            Assert.Equal(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(headline));

            // El nombre técnico y el estado técnico solo aparecen dentro del detalle técnico, que empieza plegado.
            var technical = window.GetLogicalDescendants().OfType<Expander>().Single(e => Equals(e.Header, "Detalle técnico"));
            Assert.False(technical.IsExpanded);
            Assert.All(
                window.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.Text == "Warning"),
                t => Assert.Contains(technical, t.GetLogicalAncestors()));

            var list = window.ComponentList;
            Assert.Equal("Componentes", AutomationProperties.GetName(list));
            Assert.Equal(5, list.ItemCount);
            var items = list.Items.Cast<ListBoxItem>().ToList();
            Assert.All(items, i => Assert.True(i.Focusable));
            Assert.Contains(items, i => AutomationProperties.GetName(i)?.StartsWith("RAM: atención") == true);

            // Se puede recorrer con el teclado. Antes, Avalonia debe terminar de mostrar la lista.
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, list.SelectedIndex);
            Assert.True(items[0].Focus());
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            Assert.Equal(1, list.SelectedIndex);

            // Al actualizar, se mantienen la selección y el foco, y el panel derecho muestra el dato nuevo.
            list.SelectedIndex = 0;
            Assert.True(items[0].Focus());
            window.Update(State(Snapshot(memory: 4)));
            Assert.Equal(0, list.SelectedIndex);
            Assert.Same(items[0], list.Items[0]);
            Assert.True(items[0].IsFocused);
            Assert.Contains(Texts(), t => t?.Contains("4 u") == true);

            technical.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(Texts(), t => t == "memory.m");
            Assert.Contains(Texts(), t => t == "Warning");

            window.Update(State(null));
            Assert.Contains(Texts(), t => t == "Sin datos del servicio");
            Assert.Equal(0, list.ItemCount);
            Assert.DoesNotContain(AllTexts(), t => t?.Contains("4 u") == true);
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
