using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;

namespace Atalaya.App;

public sealed class AtalayaApp : Application
{
    private AppController? _controller;

    public override void Initialize()
    {
        Name = "Atalaya";
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // En las pruebas no se crean la bandeja ni la conexión con el servicio.
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _controller = new AppController(this, desktop, Program.CreatePlatform);
            desktop.Exit += (_, _) => _controller.Dispose();
            _controller.Start(showWindow: desktop.Args?.Contains(Program.TrayArgument) != true);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
