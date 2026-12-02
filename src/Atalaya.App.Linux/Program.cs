using Avalonia;
using Avalonia.Controls;

namespace Atalaya.App;

internal static class Program
{
    /// <summary>Inicia la app en la bandeja, sin mostrar la ventana.</summary>
    public const string TrayArgument = "--tray";

    private static SingleInstance? _instance;

    /// <summary>Piezas de Linux para la app; Windows tiene las suyas.</summary>
    public static IAppPlatform CreatePlatform(Window window) => new LinuxAppPlatform(_instance);

    public static int Main(string[] args)
    {
        // Solo puede haber una copia por sesión, para no repetir los avisos. La carpeta es solo del usuario.
        // shortcut: sin XDG_RUNTIME_DIR no se comprueba la copia única; buscar otra carpeta si aparece un escritorio así.
        if (Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } runtime)
        {
            _instance = SingleInstance.TryAcquire(
                Path.Combine(runtime, "atalaya-app.sock"), requestShow: !args.Contains(TrayArgument));
            if (_instance is null)
                return 0;
        }

        return AppBuilder.Configure<AtalayaApp>()
            .UsePlatformDetect()
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }
}
