using System.ComponentModel;
using System.Diagnostics;
using Atalaya.Core;
using Atalaya.Linux;
using Avalonia.Threading;

namespace Atalaya.App;

/// <summary>Piezas de Linux: socket del servicio, avisos del escritorio con notify-send y copia única.</summary>
internal sealed class LinuxAppPlatform(SingleInstance? instance) : IAppPlatform
{
    private const string NotifySend = "/usr/bin/notify-send";
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);

    public async Task<MachineSnapshot?> ReadSnapshotAsync() =>
        SnapshotSocket.FindUid(LinuxPaths.ServiceUser) is { } uid
        && await SnapshotSocket.ReadAsync(LinuxPaths.Socket, uid, ReadTimeout) is { } json
            ? MachineSnapshot.Parse(json)
            : null;

    /// <summary>Si falta notify-send, devuelve false: el aviso sigue pendiente y visible en la ventana.</summary>
    public bool ShowNotification(string title, string text, bool isCritical)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(NotifySend, NotifyArguments(title, text, isCritical))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            return process is not null;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    /// <summary>El escritorio quita el aviso por su cuenta.</summary>
    public void HideNotification()
    {
    }

    public void OnShowRequest(Action show) => instance?.Listen(() => Dispatcher.UIThread.Post(show));

    public void Dispose() => instance?.Dispose();

    /// <summary>
    /// Argumentos fijos y sin shell. «--» impide que el texto se lea como una opción, y se escapa porque el escritorio
    /// puede interpretar etiquetas en el texto del aviso.
    /// </summary>
    internal static IReadOnlyList<string> NotifyArguments(string title, string text, bool isCritical) =>
    [
        "--app-name=Atalaya", $"--urgency={(isCritical ? "critical" : "normal")}", "--", title,
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;"),
    ];
}
