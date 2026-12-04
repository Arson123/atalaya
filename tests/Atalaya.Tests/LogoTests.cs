using Atalaya.App;
using Atalaya.Core;
using Avalonia.Media;

namespace Atalaya.Tests;

public sealed class LogoTests
{
    private static readonly string Root = FindRoot();

    [Fact]
    public void SvgInAssets_IsTheSameLogoAsTheCode() =>
        Assert.Equal(Logo.Svg(), File.ReadAllText(Path.Combine(Root, "assets", "atalaya.svg")).ReplaceLineEndings("\n"));

    [Fact]
    public void ProgramIcon_HasEveryWindowsSize()
    {
        // Cabecera ICO: reservado, tipo 1 (icono), número de imágenes y, por imagen, 16 bytes con el ancho primero (0 = 256).
        var ico = File.ReadAllBytes(Path.Combine(Root, "src", "Atalaya.App", "Assets", "atalaya.ico"));
        Assert.Equal(0, BitConverter.ToUInt16(ico, 0));
        Assert.Equal(1, BitConverter.ToUInt16(ico, 2));
        var count = BitConverter.ToUInt16(ico, 4);
        int[] sizes = [.. Enumerable.Range(0, count).Select(i => ico[6 + 16 * i] is 0 ? 256 : ico[6 + 16 * i])];
        Assert.Equal([16, 24, 32, 48, 256], sizes);
    }

    [Fact]
    public void BrandColors_HaveEnoughContrast()
    {
        // Texto: WCAG AA (4,5:1) sobre los fondos de Fluent. Torre blanca sobre la teja: 3:1, el mínimo para gráficos.
        // El nombre va en la cabecera, sobre el fondo suave del estado.
        foreach (var dark in new[] { false, true })
        {
            var text = Color(Logo.Text(dark));
            Assert.True(Contrast(text, dark ? Avalonia.Media.Color.Parse("#1C1C1C") : Colors.White) >= 4.5, $"ventana, oscuro={dark}");
            foreach (var status in new HealthStatus?[] { HealthStatus.Ok, HealthStatus.Warning, HealthStatus.Critical, null })
                Assert.True(Contrast(text, Color(StatusColors.Soft(status, dark))) >= 4.5, $"cabecera {status}, oscuro={dark}");
        }

        Assert.True(Contrast(Colors.White, Logo.TileTop) >= 3, "torre sobre la teja");
    }

    private static Color Color(IBrush brush) => ((ISolidColorBrush)brush).Color;

    [Theory]
    [InlineData("atalaya.desktop")]
    [InlineData("atalaya-autostart.desktop")]
    public void LinuxShortcuts_UseTheLogo(string file) =>
        Assert.Contains("Icon=atalaya\n", File.ReadAllText(Path.Combine(Root, "deploy", "linux", file)).ReplaceLineEndings("\n"));

    private static double Contrast(Color a, Color b)
    {
        static double Luminance(Color c)
        {
            static double Channel(byte v) => v / 255.0 is var x && x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
            return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        }

        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static string FindRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Atalaya.slnx")))
            root = root.Parent;
        return root?.FullName ?? throw new InvalidOperationException("No se encontró la raíz del repositorio.");
    }
}
