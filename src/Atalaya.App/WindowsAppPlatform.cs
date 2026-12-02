using Atalaya.Core;
using Atalaya.Windows;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Atalaya.App;

/// <summary>Piezas de Windows: canal con nombre, avisos de Windows y evento para abrir la ventana.</summary>
internal sealed class WindowsAppPlatform(Window window) : IAppPlatform
{
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);

    private readonly WindowsNotification _notification = new(window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
    private RegisteredWaitHandle? _showRequest;

    public async Task<MachineSnapshot?> ReadSnapshotAsync() =>
        SnapshotPipe.FindServiceSid() is { } owner
        && await SnapshotPipe.ReadAsync(SnapshotPipe.DefaultName, owner, ReadTimeout) is { } json
            ? MachineSnapshot.Parse(json)
            : null;

    public bool ShowNotification(string title, string text, bool isCritical) =>
        _notification.Show(title, text, isCritical);

    public void HideNotification() => _notification.Hide();

    public void OnShowRequest(Action show) =>
        _showRequest = ThreadPool.RegisterWaitForSingleObject(
            Program.ShowRequest, (_, _) => Dispatcher.UIThread.Post(show), null, Timeout.Infinite, false);

    public void Dispose()
    {
        _showRequest?.Unregister(null);
        _notification.Dispose();
    }
}
