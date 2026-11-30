using System.Runtime.InteropServices;

namespace Atalaya.Windows;

/// <summary>
/// Muestra avisos de Windows, porque Avalonia solo los muestra dentro de su ventana. Añade un icono temporal a la
/// bandeja, que hay que quitar después con Hide.
/// </summary>
public sealed class WindowsNotification(IntPtr window) : IDisposable
{
    private const int Add = 0;
    private const int Modify = 1;
    private const int Delete = 2;
    private const int IconAndTip = 0x2 | 0x4;
    private const int Info = 0x10;
    private const int WarningIcon = 2;
    private const int ErrorIcon = 3;

    private NotifyIconData _data = new()
    {
        Size = Marshal.SizeOf<NotifyIconData>(),
        Window = window,
        Id = 1,
        Icon = LoadIcon(IntPtr.Zero, new IntPtr(32515)),
        Tip = "Aviso de Atalaya",
        Text = "",
        Title = "",
    };

    private bool _isVisible;

    /// <summary>Devuelve true solo si Windows aceptó el aviso.</summary>
    public bool Show(string title, string text, bool isCritical)
    {
        if (!_isVisible)
        {
            _data.Flags = IconAndTip;
            _isVisible = Shell_NotifyIcon(Add, ref _data);
            if (!_isVisible)
                return false;
        }

        _data.Flags = Info;
        _data.Title = title;
        _data.Text = text;
        _data.InfoFlags = isCritical ? ErrorIcon : WarningIcon;
        return Shell_NotifyIcon(Modify, ref _data);
    }

    public void Hide()
    {
        if (!_isVisible)
            return;

        Shell_NotifyIcon(Delete, ref _data);
        _isVisible = false;
    }

    public void Dispose() => Hide();

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(int message, ref NotifyIconData data);

    [DllImport("user32.dll", EntryPoint = "LoadIconW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr LoadIcon(IntPtr instance, IntPtr name);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int Size;
        public IntPtr Window;
        public int Id;
        public int Flags;
        public int CallbackMessage;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public int State;
        public int StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Text;
        public int Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
        public int InfoFlags;
        public Guid ItemId;
        public IntPtr BalloonIcon;
    }
}
