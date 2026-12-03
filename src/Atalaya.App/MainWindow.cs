using Atalaya.Core;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace Atalaya.App;

/// <summary>
/// Ventana principal. Los textos se actualizan sin reconstruir la ventana, para no mover el foco del teclado ni la
/// posición del lector de pantalla.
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

    private readonly TextBlock _status = new() { FontSize = 22, FontWeight = FontWeight.Bold, Foreground = Brushes.White };
    private readonly Border _statusBadge = new() { CornerRadius = new(6), Padding = new(12, 6) };
    private readonly TextBlock _coverage = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _age = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _message = Wrapped(FontWeight.Bold);
    private readonly TextBlock _unmonitored = Wrapped(FontWeight.Bold);
    private readonly StackPanel _details = new() { Spacing = 8 };
    private readonly StackPanel _alerts = new() { Spacing = 8 };
    private readonly List<ComponentRow> _rows = [];
    private DisplayState? _state;
    private bool _isExiting;

    public MainWindow()
    {
        Title = "Atalaya";
        Width = 960;
        Height = 700;
        MinWidth = 480;
        MinHeight = 400;

        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Assertive);
        AutomationProperties.SetHeadingLevel(_status, 1);
        AutomationProperties.SetLiveSetting(_message, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(ComponentList, "Componentes");
        ComponentList.SelectionChanged += (_, _) => UpdateDetails();

        Content = CreateLayout();
        Update(DisplayState.Create(null, DateTimeOffset.UtcNow));
    }

    public ListBox ComponentList { get; } = new() { SelectionMode = SelectionMode.Single };

    public void Update(DisplayState state)
    {
        _state = state;
        _status.Text = $"Equipo: {state.StatusText}";
        _statusBadge.Background = StatusColors.For(state.Status);
        _coverage.Text = $"Cobertura: {state.Coverage}";
        _age.Text = $"Última lectura: {state.Age}";
        SetOptional(_message, state.Message);
        SetOptional(_unmonitored, state.Unmonitored);

        UpdateComponents(state.Components);
        UpdateDetails();
        UpdateTexts(_alerts, state.Alerts.Count > 0 ? state.Alerts : ["No hay avisos."]);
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

    private Control CreateLayout()
    {
        _statusBadge.Child = _status;
        var header = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var control in new Control[] { _statusBadge, _coverage, _age })
        {
            control.Margin = new Thickness(0, 0, 20, 8);
            header.Children.Add(control);
        }

        var top = new StackPanel { Spacing = 8, Children = { header, _message, _unmonitored } };

        var limitations = new StackPanel { Spacing = 8 };
        UpdateTexts(limitations, Limitations[1..]);
        var bottom = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new Expander
                {
                    Header = "Últimos avisos",
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Content = new ScrollViewer { MaxHeight = 180, Content = _alerts },
                },
                new Expander
                {
                    Header = "Otras limitaciones",
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Content = limitations,
                },
                new TextBlock { Text = Limitations[0], TextWrapping = TextWrapping.Wrap },
            },
        };

        var detailsTitle = new TextBlock { Text = "Detalle", FontSize = 18, FontWeight = FontWeight.Bold };
        AutomationProperties.SetHeadingLevel(detailsTitle, 2);
        var details = new DockPanel { Margin = new Thickness(0, 12) };
        DockPanel.SetDock(detailsTitle, Dock.Top);
        details.Children.Add(detailsTitle);
        details.Children.Add(new ScrollViewer
        {
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _details,
        });

        ScrollViewer.SetHorizontalScrollBarVisibility(ComponentList, ScrollBarVisibility.Disabled);
        ComponentList.Margin = new Thickness(0, 12);
        var center = new Grid { RowDefinitions = new("3*,2*") };
        center.Children.Add(ComponentList);
        Grid.SetRow(details, 1);
        center.Children.Add(details);

        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(center);
        return root;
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

    private void UpdateDetails()
    {
        var index = ComponentList.SelectedIndex;
        IReadOnlyList<string> details = _state is not null && index >= 0 && index < _state.Components.Count
            ? [.. _state.Components[index].Details.Select(d => $"{d.Metric} | {d.Status} | {d.Value} | {d.Reason}")]
            : [];
        UpdateTexts(_details, details);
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

    private static TextBlock Wrapped(FontWeight weight = FontWeight.Normal) =>
        new() { TextWrapping = TextWrapping.Wrap, FontWeight = weight };

    private sealed class ComponentRow
    {
        private readonly TextBlock _status = new()
        {
            Foreground = Brushes.White,
            FontWeight = FontWeight.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        private readonly Border _badge = new()
        {
            CornerRadius = new(4),
            Padding = new(8, 3),
            Width = 110,
            VerticalAlignment = VerticalAlignment.Center,
        };

        private readonly TextBlock _title = Wrapped(FontWeight.Bold);
        private readonly TextBlock _reason = Wrapped();

        public ComponentRow(string name)
        {
            Name = name;
            _badge.Child = _status;
            var texts = new StackPanel { Margin = new Thickness(12, 0, 0, 0), Children = { _title, _reason } };
            var grid = new Grid { ColumnDefinitions = new("Auto,*") };
            grid.Children.Add(_badge);
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);
            Item = new ListBoxItem { Content = grid };
        }

        public string Name { get; }

        public ListBoxItem Item { get; }

        public void Update(DisplayComponent component)
        {
            _status.Text = component.StatusText;
            _badge.Background = StatusColors.For(component.Status);
            _title.Text = $"{component.Name} ({component.Coverage})";
            _reason.Text = component.Summary;
            AutomationProperties.SetName(
                Item,
                $"{component.Name}: {component.StatusText}. Cobertura: {component.Coverage}. {component.Summary}");
        }
    }
}

/// <summary>Colores con buen contraste con texto blanco. El estado también se muestra siempre con texto.</summary>
internal static class StatusColors
{
    private static readonly IBrush Ok = Brush.Parse("#1B7F3B");
    private static readonly IBrush Warning = Brush.Parse("#8A5A00");
    private static readonly IBrush Critical = Brush.Parse("#B3261E");
    private static readonly IBrush Unknown = Brush.Parse("#5F6368");

    public static IBrush For(HealthStatus? status) => status switch
    {
        HealthStatus.Ok => Ok,
        HealthStatus.Warning => Warning,
        HealthStatus.Critical => Critical,
        _ => Unknown,
    };
}
