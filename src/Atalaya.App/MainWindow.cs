using Atalaya.Core;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace Atalaya.App;

/// <summary>
/// Ventana principal en dos paneles: componentes a la izquierda y el elegido a la derecha. Los controles se reutilizan
/// al actualizar, para no mover el foco del teclado ni la posición del lector de pantalla.
/// </summary>
public sealed class MainWindow : Window
{
    private static readonly string[] Limitations =
    [
        "SMART no predice todas las fallas: entre el 23 % y más del 50 % de las fallas de disco llegan sin aviso. "
            + "Haz copias de seguridad y usa redundancia.",
        "Los atributos SMART 187 y 188 los reportan casi solo los discos Seagate.",
        "En NVMe, percentage_used es una estimación; superar el 100 % no implica una falla inminente.",
        "Lo previsto para macOS se basa en herramientas de la comunidad, no en documentación de Apple.",
    ];

    // Por debajo de este ancho, la lista pasa encima del detalle.
    private const double NarrowWidth = 720;

    private readonly Border _header = new() { Padding = new(24, 16, 24, 20) };
    private readonly TextBlock _brand = Text(15, FontWeight.SemiBold);
    private readonly StatusIcon _headerIcon = new(56, 28);
    private readonly TextBlock _headline = Text(26, FontWeight.SemiBold);
    private readonly TextBlock _subline = Text(15);
    private readonly TextBlock _meta = Secondary();
    private readonly Border _info = new() { CornerRadius = new(6), Padding = new(12, 8), Margin = new(0, 12, 0, 0) };
    private readonly TextBlock _infoText = Text(14);

    // En ventanas estrechas, toda la página se desplaza; en anchas, solo cada panel.
    private readonly ScrollViewer _page = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly Grid _center = new() { Margin = new(24, 16, 24, 0) };
    private readonly ScrollViewer _detailScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly TextBlock _componentTitle = Text(22, FontWeight.SemiBold);
    private readonly Pill _componentPill = new();
    private readonly TextBlock _componentSummary = Text(15);
    private readonly StackPanel _cards = new() { Spacing = 10 };
    private readonly TextBlock _okCount = Secondary();
    private readonly Expander _technical = new() { Header = "Detalle técnico", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel _technicalRows = new() { Spacing = 16 };

    private readonly Expander _alertsExpander = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel _alerts = new() { Spacing = 8 };

    private readonly List<ComponentRow> _rows = [];
    private readonly List<ProblemCard> _cardPool = [];
    private readonly List<DetailBlock> _detailPool = [];
    private DisplayState? _state;
    private bool _isExiting;

    public MainWindow()
    {
        Title = "Atalaya";
        Icon = Logo.Icon(64);
        Width = 960;
        Height = 700;
        MinWidth = 480;
        MinHeight = 400;

        AutomationProperties.SetLiveSetting(_headline, AutomationLiveSetting.Assertive);
        AutomationProperties.SetHeadingLevel(_headline, 1);
        AutomationProperties.SetHeadingLevel(_componentTitle, 2);
        AutomationProperties.SetName(ComponentList, "Componentes");
        ComponentList.SelectionChanged += (_, _) => UpdateDetail();
        ActualThemeVariantChanged += (_, _) => Refresh();

        Content = CreateLayout();
        Update(DisplayState.Create(null, DateTimeOffset.UtcNow));
    }

    public ListBox ComponentList { get; } = new() { SelectionMode = SelectionMode.Single };

    private bool IsDark => ActualThemeVariant == ThemeVariant.Dark;

    public void Update(DisplayState state)
    {
        _state = state;
        Refresh();
    }

    /// <summary>Cierra la ventana de verdad, en lugar de ocultarla.</summary>
    public void CloseForExit()
    {
        _isExiting = true;
        Close();
    }

    /// <summary>Solo se oculta si la cierra el usuario: cancelar otros cierres bloquearía el apagado de Windows.</summary>
    internal static bool ShouldHide(WindowCloseReason reason) => reason == WindowCloseReason.WindowClosing;

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_isExiting && ShouldHide(e.CloseReason))
        {
            e.Cancel = true;
            Hide();
        }

        base.OnClosing(e);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        ApplyWidth(e.NewSize.Width < NarrowWidth);
    }

    private void Refresh()
    {
        if (_state is not { } state)
            return;

        var dark = IsDark;
        _brand.Foreground = Logo.Text(dark);
        _header.Background = StatusColors.Soft(state.Status, dark);
        _headerIcon.Update(state.Status, unmonitored: false);
        _headline.Text = state.Headline;
        SetOptional(_subline, state.Subline);
        SetOptional(_meta, state.Message is null ? $"{state.Coverage} · actualizado {state.Age}" : null);
        _infoText.Text = state.Message ?? state.Unmonitored;
        _info.IsVisible = _infoText.Text is not null;
        _info.Background = StatusColors.Soft(HealthStatus.Unknown, dark);
        _infoText.Foreground = StatusColors.Accent(HealthStatus.Unknown, dark);

        UpdateComponents(state.Components);
        _center.IsVisible = state.Components.Count > 0;
        UpdateDetail();

        _alertsExpander.Header = $"Avisos recientes ({state.Alerts.Count})";
        UpdateTexts(_alerts, state.Alerts.Count > 0 ? state.Alerts : ["No hay avisos."]);
    }

    private Control CreateLayout()
    {
        _info.Child = _infoText;
        var headerTexts = new StackPanel
        {
            Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { _headline, _subline, _meta },
        };
        var headerGrid = new Grid { ColumnDefinitions = new("Auto,*") };
        _headerIcon.Margin = new Thickness(0, 0, 18, 0);
        headerGrid.Children.Add(_headerIcon);
        Grid.SetColumn(headerTexts, 1);
        headerGrid.Children.Add(headerTexts);
        // Marca: el dibujo es decorativo; el nombre sí se lee.
        var mark = new Image { Source = new DrawingImage(Logo.CreateDrawing()), Width = 22, Height = 22, Margin = new(0, 0, 8, 0) };
        AutomationProperties.SetAccessibilityView(mark, AccessibilityView.Raw);
        _brand.Text = "Atalaya";
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 0, 14), Children = { mark, _brand } };
        _header.Child = new StackPanel { Children = { brand, headerGrid, _info } };

        ScrollViewer.SetHorizontalScrollBarVisibility(ComponentList, ScrollBarVisibility.Disabled);
        _technical.Content = _technicalRows;
        var titleRow = new DockPanel { Margin = new(0, 0, 0, 4) };
        DockPanel.SetDock(_componentPill, Dock.Right);
        titleRow.Children.Add(_componentPill);
        titleRow.Children.Add(_componentTitle);
        _detailScroll.Content = new StackPanel
        {
            Spacing = 12,
            Margin = new(0, 0, 8, 16),
            Children = { titleRow, _componentSummary, _cards, _okCount, _technical },
        };
        _center.Children.Add(ComponentList);
        _center.Children.Add(_detailScroll);
        ApplyWidth(narrow: false);

        var limitations = new StackPanel { Spacing = 8 };
        UpdateTexts(limitations, Limitations[1..]);
        _alertsExpander.Content = new ScrollViewer { MaxHeight = 180, Content = _alerts };
        var smart = Secondary();
        smart.Text = Limitations[0];
        var footer = new StackPanel
        {
            Spacing = 8,
            Margin = new(24, 12, 24, 16),
            Children =
            {
                _alertsExpander,
                new Expander
                {
                    Header = "Qué no puede vigilar Atalaya",
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Content = limitations,
                },
                smart,
            },
        };

        var root = new DockPanel();
        DockPanel.SetDock(_header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(_header);
        root.Children.Add(footer);
        root.Children.Add(_center);
        _page.Content = root;
        return _page;
    }

    private void ApplyWidth(bool narrow)
    {
        _page.VerticalScrollBarVisibility = narrow ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        _center.ColumnDefinitions = narrow ? new("*") : new("300,*");
        _center.RowDefinitions = narrow ? new("Auto,*") : new("*");
        ComponentList.MaxHeight = narrow ? 200 : double.PositiveInfinity;
        ComponentList.Margin = narrow ? new(0, 0, 0, 12) : new(0, 0, 20, 0);
        Grid.SetColumn(_detailScroll, narrow ? 0 : 1);
        Grid.SetRow(_detailScroll, narrow ? 1 : 0);
    }

    private void UpdateComponents(IReadOnlyList<DisplayComponent> components)
    {
        if (!_rows.Select(r => r.Name).SequenceEqual(components.Select(c => c.Name)))
        {
            var selected = ComponentList.SelectedIndex >= 0 ? _rows[ComponentList.SelectedIndex].Name : null;
            ComponentList.Items.Clear();
            _rows.Clear();
            foreach (var component in components)
            {
                var row = new ComponentRow(component.Name);
                _rows.Add(row);
                ComponentList.Items.Add(row.Item);
            }

            var index = _rows.FindIndex(r => r.Name == selected);
            ComponentList.SelectedIndex = _rows.Count == 0 ? -1 : Math.Max(0, index);
        }

        for (var i = 0; i < components.Count; i++)
            _rows[i].Update(components[i]);
    }

    private void UpdateDetail()
    {
        var index = ComponentList.SelectedIndex;
        var component = _state is not null && index >= 0 && index < _state.Components.Count
            ? _state.Components[index]
            : null;
        _detailScroll.IsVisible = component is not null;
        if (component is null)
        {
            Resize(_cardPool, _cards, 0, () => new ProblemCard());
            Resize(_detailPool, _technicalRows, 0, () => new DetailBlock());
            return;
        }

        var dark = IsDark;
        _componentTitle.Text = component.Name;
        _componentPill.Update(component.Status, component.StatusText);
        SetOptional(_componentSummary, component.Problems.Count == 0 ? component.Summary : null);

        Resize(_cardPool, _cards, component.Problems.Count, () => new ProblemCard());
        for (var i = 0; i < component.Problems.Count; i++)
            _cardPool[i].Update(component.Problems[i], dark);

        SetOptional(_okCount, component.Problems.Count > 0 && component.OkCount > 0
            ? component.OkCount == 1 ? "Otro dato está bien." : $"Otros {component.OkCount} datos están bien."
            : null);

        Resize(_detailPool, _technicalRows, component.Details.Count, () => new DetailBlock());
        for (var i = 0; i < component.Details.Count; i++)
            _detailPool[i].Update(component.Details[i]);
    }

    /// <summary>Añade o quita controles del final, sin reconstruir los que ya existen.</summary>
    private static void Resize<T>(List<T> pool, StackPanel panel, int count, Func<T> create)
        where T : Control
    {
        while (pool.Count > count)
        {
            panel.Children.Remove(pool[^1]);
            pool.RemoveAt(pool.Count - 1);
        }

        while (pool.Count < count)
        {
            var control = create();
            pool.Add(control);
            panel.Children.Add(control);
        }
    }

    private static void UpdateTexts(StackPanel panel, IReadOnlyList<string> texts)
    {
        while (panel.Children.Count > texts.Count)
            panel.Children.RemoveAt(panel.Children.Count - 1);
        while (panel.Children.Count < texts.Count)
        {
            // Se pueden recorrer con el teclado y copiar.
            panel.Children.Add(new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, Focusable = true });
        }

        for (var i = 0; i < texts.Count; i++)
            ((SelectableTextBlock)panel.Children[i]).Text = texts[i];
    }

    private static void SetOptional(TextBlock block, string? text)
    {
        block.Text = text;
        block.IsVisible = text is not null;
    }

    private static TextBlock Text(double size, FontWeight weight = FontWeight.Normal) =>
        new() { FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap };

    /// <summary>Texto secundario: más pequeño y algo más suave, con contraste suficiente en los dos temas.</summary>
    private static TextBlock Secondary() => new() { FontSize = 13, Opacity = 0.85, TextWrapping = TextWrapping.Wrap };

    internal static string Symbol(HealthStatus? status) => status switch
    {
        HealthStatus.Ok => "✓",
        HealthStatus.Warning => "!",
        HealthStatus.Critical => "✕",
        HealthStatus.Unknown => "?",
        _ => "i",
    };

    /// <summary>Círculo de color con el símbolo del estado. El lector de pantalla lo ignora: el estado va en texto.</summary>
    private sealed class StatusIcon : Border
    {
        private readonly TextBlock _symbol;

        public StatusIcon(double size, double fontSize)
        {
            Width = size;
            Height = size;
            CornerRadius = new(size / 2);
            VerticalAlignment = VerticalAlignment.Center;
            _symbol = new()
            {
                FontSize = fontSize,
                FontWeight = FontWeight.Bold,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Child = _symbol;
            AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        }

        public void Update(HealthStatus? status, bool unmonitored)
        {
            Background = StatusColors.Badge(status);
            _symbol.Text = unmonitored ? "–" : Symbol(status);
        }
    }

    /// <summary>Estado en una etiqueta redondeada, con texto blanco sobre el color del estado.</summary>
    private sealed class Pill : Border
    {
        private readonly TextBlock _text = new() { FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White };

        public Pill()
        {
            CornerRadius = new(12);
            Padding = new(12, 4);
            VerticalAlignment = VerticalAlignment.Center;
            Child = _text;
        }

        public void Update(HealthStatus? status, string text)
        {
            Background = StatusColors.Badge(status);
            _text.Text = text;
        }
    }

    private sealed class ComponentRow
    {
        private readonly StatusIcon _icon = new(30, 15) { Margin = new(0, 0, 12, 0) };
        private readonly TextBlock _name = Text(15, FontWeight.SemiBold);
        private readonly TextBlock _status = Secondary();

        public ComponentRow(string name)
        {
            Name = name;
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _name, _status } };
            var grid = new Grid { ColumnDefinitions = new("Auto,*"), Margin = new(2, 4) };
            grid.Children.Add(_icon);
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);
            Item = new ListBoxItem { Content = grid };
        }

        public string Name { get; }

        public ListBoxItem Item { get; }

        public void Update(DisplayComponent component)
        {
            _icon.Update(component.Status, component.IsUnmonitored);
            _name.Text = component.Name;
            _status.Text = $"{component.StatusText} · {component.Coverage}";
            AutomationProperties.SetName(
                Item,
                $"{component.Name}: {component.StatusText.ToLowerInvariant()}. {component.Coverage}. {component.Summary}");
        }
    }

    /// <summary>Un dato con problema: título claro, valor, límite y motivo, sobre el color suave de su estado.</summary>
    private sealed class ProblemCard : Border
    {
        private readonly TextBlock _title = Text(15, FontWeight.SemiBold);
        private readonly TextBlock _status = new() { FontSize = 13, FontWeight = FontWeight.SemiBold, Margin = new(12, 0, 0, 0) };
        private readonly TextBlock _model = Secondary();
        private readonly TextBlock _value = Text(14);
        private readonly TextBlock _note = Text(14);

        public ProblemCard()
        {
            CornerRadius = new(6);
            BorderThickness = new(4, 0, 0, 0);
            Padding = new(14, 10);
            var top = new DockPanel();
            DockPanel.SetDock(_status, Dock.Right);
            top.Children.Add(_status);
            top.Children.Add(_title);
            Child = new StackPanel { Spacing = 4, Children = { top, _model, _value, _note } };
        }

        public void Update(DisplayProblem problem, bool dark)
        {
            Background = StatusColors.Soft(problem.Status, dark);
            BorderBrush = StatusColors.Accent(problem.Status, dark);
            _status.Foreground = StatusColors.Accent(problem.Status, dark);
            _title.Text = problem.Title;
            _status.Text = problem.StatusText;
            SetOptional(_model, problem.Model);
            var value = string.Join(" · ", new[]
            {
                problem.Value is null ? null : $"Valor: {problem.Value}",
                problem.Limit is null ? null : $"Límite: {problem.Limit}",
            }.OfType<string>());
            SetOptional(_value, value.Length > 0 ? value : null);
            SetOptional(_note, problem.Note);
        }
    }

    /// <summary>Todos los campos técnicos de un dato, en dos columnas, que se pueden seleccionar y copiar.</summary>
    private sealed class DetailBlock : StackPanel
    {
        private static readonly string[] Fields = ["Estado", "Valor", "Límite", "Modelo", "Fuente", "Fecha", "Motivo"];

        private readonly SelectableTextBlock _metric = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock[] _labels = new TextBlock[Fields.Length];
        private readonly SelectableTextBlock[] _values = new SelectableTextBlock[Fields.Length];

        public DetailBlock()
        {
            Spacing = 4;
            var grid = new Grid
            {
                ColumnDefinitions = new("Auto,*"),
                RowDefinitions = new(string.Join(",", Fields.Select(_ => "Auto"))),
            };
            for (var i = 0; i < Fields.Length; i++)
            {
                _labels[i] = new TextBlock { Text = Fields[i], FontSize = 13, Opacity = 0.85, Margin = new(0, 0, 16, 2) };
                _values[i] = new SelectableTextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap };
                Grid.SetRow(_labels[i], i);
                Grid.SetRow(_values[i], i);
                Grid.SetColumn(_values[i], 1);
                grid.Children.Add(_labels[i]);
                grid.Children.Add(_values[i]);
            }

            Children.Add(_metric);
            Children.Add(grid);
        }

        public void Update(DisplayDetail detail)
        {
            _metric.Text = detail.Metric;
            string?[] values = [detail.Status, detail.Value, detail.Limit, detail.Model, detail.Source, detail.Date, detail.Reason];
            for (var i = 0; i < values.Length; i++)
            {
                _values[i].Text = values[i];
                _values[i].IsVisible = _labels[i].IsVisible = values[i] is not null;
            }
        }
    }
}
