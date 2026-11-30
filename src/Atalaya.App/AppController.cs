using System.Globalization;
using Atalaya.Core;
using Atalaya.Windows;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Atalaya.App;

/// <summary>Conecta el servicio con la ventana, la bandeja y los avisos. La app solo lee datos.</summary>
internal sealed class AppController : IDisposable
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan NotificationDuration = TimeSpan.FromSeconds(15);

    private readonly IClassicDesktopStyleApplicationLifetime _desktop;
    private readonly MainWindow _window = new();
    private readonly TrayIcon _tray = new();
    private readonly WindowsNotification _notification;
    private readonly DispatcherTimer _timer = new() { Interval = RefreshInterval };
    private readonly RegisteredWaitHandle _showRequest;
    private readonly AlertInbox _inbox = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Atalaya", "avisos.txt"));

    private HealthStatus? _iconStatus;
    private bool _isRefreshing;

    public AppController(Application app, IClassicDesktopStyleApplicationLifetime desktop)
    {
        _desktop = desktop;
        _notification = new WindowsNotification(_window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);

        var show = new NativeMenuItem("Mostrar Atalaya");
        show.Click += (_, _) => ShowWindow();
        var exit = new NativeMenuItem("Salir (dejarás de recibir avisos)");
        exit.Click += (_, _) => Exit();
        _tray.Menu = [show, exit];
        _tray.Clicked += (_, _) => ShowWindow();
        UpdateTray(DisplayState.Create(null, DateTimeOffset.UtcNow));
        TrayIcon.SetIcons(app, [_tray]);

        // Si se vuelve a abrir la app, se muestra esta ventana.
        _showRequest = ThreadPool.RegisterWaitForSingleObject(
            Program.ShowRequest, (_, _) => Dispatcher.UIThread.Post(ShowWindow), null, Timeout.Infinite, false);
        _timer.Tick += async (_, _) => await RefreshAsync();
    }

    public void Start(bool showWindow)
    {
        if (showWindow)
            ShowWindow();
        _timer.Start();
        Dispatcher.UIThread.Post(async () => await RefreshAsync());
    }

    public void Dispose()
    {
        _timer.Stop();
        _showRequest.Unregister(null);
        _notification.Dispose();
        _tray.Dispose();
    }

    private async Task RefreshAsync()
    {
        if (_isRefreshing)
            return;

        _isRefreshing = true;
        try
        {
            var snapshot = await Task.Run(ReadSnapshotAsync);
            var now = DateTimeOffset.UtcNow;
            Show(DisplayState.Create(snapshot, now));
            if (snapshot is not null && DisplayState.IsUsable(snapshot, now))
                Notify(snapshot.Alerts);
        }
        catch (Exception)
        {
            // Ante cualquier error inesperado se muestra Unknown, nunca el último estado.
            Show(DisplayState.Create(null, DateTimeOffset.UtcNow));
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    private static async Task<MachineSnapshot?> ReadSnapshotAsync() =>
        SnapshotPipe.FindServiceSid() is { } owner
        && await SnapshotPipe.ReadAsync(SnapshotPipe.DefaultName, owner, ReadTimeout) is { } json
            ? MachineSnapshot.Parse(json)
            : null;

    private void Show(DisplayState state)
    {
        _window.Update(state);
        UpdateTray(state);
    }

    private void Notify(IReadOnlyList<SnapshotAlert> alerts)
    {
        var pending = _inbox.Pending(alerts);
        if (pending.Count == 0)
            return;

        var (title, text) = NotificationText.Create(pending);
        if (!_notification.Show(title, text, pending.Any(a => a.Severity == HealthStatus.Critical)))
            return;

        _inbox.MarkShown(pending);
        DispatcherTimer.RunOnce(_notification.Hide, NotificationDuration);
    }

    private void UpdateTray(DisplayState state)
    {
        _tray.ToolTipText = $"Atalaya: {state.StatusText}";
        if (_iconStatus == state.Status)
            return;

        _tray.Icon = CreateIcon(state.Status);
        _iconStatus = state.Status;
    }

    /// <summary>Dibuja un símbolo distinto para cada estado, además del color.</summary>
    private static WindowIcon CreateIcon(HealthStatus status)
    {
        const int size = 32;
        var symbol = status switch
        {
            HealthStatus.Ok => "✓",
            HealthStatus.Warning => "!",
            HealthStatus.Critical => "X",
            _ => "?",
        };
        var text = new FormattedText(
            symbol, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, weight: FontWeight.Bold), 24, Brushes.White);

        using var bitmap = new RenderTargetBitmap(new PixelSize(size, size));
        using (var context = bitmap.CreateDrawingContext())
        {
            context.DrawRectangle(StatusColors.For(status), null, new Rect(0, 0, size, size), 6, 6);
            context.DrawText(text, new Point((size - text.Width) / 2, (size - text.Height) / 2));
        }

        return new WindowIcon(bitmap);
    }

    private void ShowWindow()
    {
        _window.Show();
        if (_window.WindowState == WindowState.Minimized)
            _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private void Exit()
    {
        _window.CloseForExit();
        _desktop.Shutdown();
    }
}
