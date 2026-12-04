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
        // Claro u oscuro, como el sistema.
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
        // Acento de marca (selección y foco) en lugar del color de acento del sistema.
        Styles.Add(new FluentTheme
        {
            Palettes =
            {
                [Avalonia.Styling.ThemeVariant.Light] = new Avalonia.Themes.Fluent.ColorPaletteResources { Accent = Logo.TileTop },
                [Avalonia.Styling.ThemeVariant.Dark] = new Avalonia.Themes.Fluent.ColorPaletteResources { Accent = Logo.TileTop },
            },
        });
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
