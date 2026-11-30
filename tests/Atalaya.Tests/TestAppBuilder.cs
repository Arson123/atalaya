using Atalaya.App;
using Avalonia;
using Avalonia.Headless;

namespace Atalaya.Tests;

/// <summary>Inicia la app para las pruebas, sin ventanas visibles.</summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<AtalayaApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}
