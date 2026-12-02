using Avalonia;
using Avalonia.Controls;

namespace Atalaya.App;

internal static class Program
{
    /// <summary>Inicia la app en la bandeja, sin mostrar la ventana.</summary>
    public const string TrayArgument = "--tray";

    /// <summary>Otra instancia lo activa para pedir que se muestre la ventana.</summary>
    public static EventWaitHandle ShowRequest { get; } =
        new(false, EventResetMode.AutoReset, @"Local\Atalaya.App.Show");

    /// <summary>Piezas de Windows para la app; Linux tiene las suyas.</summary>
    public static IAppPlatform CreatePlatform(Window window) => new WindowsAppPlatform(window);

    [STAThread]
    public static int Main(string[] args)
    {
        // Solo puede haber una instancia por sesión, para no repetir los avisos.
        using var mutex = new Mutex(true, @"Local\Atalaya.App", out var isFirst);
        if (!isFirst)
        {
            if (!args.Contains(TrayArgument))
                ShowRequest.Set();
            return 0;
        }

        return AppBuilder.Configure<AtalayaApp>()
            .UsePlatformDetect()
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }
}
