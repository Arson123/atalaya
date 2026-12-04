using System.Globalization;
using System.Text;
using Atalaya.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Atalaya.App;

/// <summary>
/// Logo de Atalaya: una torre vigía blanca sobre una teja azul petróleo, en una cuadrícula de 64 × 64. Es la única fuente
/// del logo: assets/atalaya.svg, el icono del programa y la imagen para GitHub se generan desde aquí.
/// </summary>
public static class Logo
{
    public enum Part { Tile, Mark, RoundedMark, Window, Leg, Brace }

    private const string TilePath = "M16,2 H48 A14,14 0 0 1 62,16 V48 A14,14 0 0 1 48,62 H16 A14,14 0 0 1 2,48 V16 A14,14 0 0 1 16,2 Z";

    public static IReadOnlyList<(string Path, Part Part)> Shapes { get; } =
    [
        (TilePath, Part.Tile),
        ("M17,21 L32,10 L47,21 Z", Part.RoundedMark), // tejado
        ("M20,21 H44 V31 H20 Z", Part.Mark), // caseta
        ("M23.5,23.5 H40.5 V28.5 H23.5 Z", Part.Window),
        ("M16,31 H48 V35.5 H16 Z", Part.RoundedMark), // mirador
        ("M24,35 L18.5,55 M40,35 L45.5,55", Part.Leg),
        ("M23,40 L41.5,50.5 M41,40 L22.5,50.5", Part.Brace),
    ];

    public static Color TileTop { get; } = Color.Parse("#15808F");
    public static Color TileBottom { get; } = Color.Parse("#0B4C59");

    private static readonly IBrush LightText = Brush.Parse("#0E5E6F");
    private static readonly IBrush DarkText = Brush.Parse("#6FC3D3");

    // Símbolo de cada estado en la insignia de la bandeja, para no depender solo del color.
    private static readonly Dictionary<HealthStatus, string> Symbols = new()
    {
        [HealthStatus.Ok] = "M39,46.5 L44,51.5 L53,41.5",
        [HealthStatus.Warning] = "M46,38 L46,47 M46,53.5 L46,53.6",
        [HealthStatus.Critical] = "M40,40 L52,52 M52,40 L40,52",
        [HealthStatus.Unknown] = "M41.5,40.5 A4.6,4.6 0 1 1 48,45 Q46,46 46,48 M46,53.5 L46,53.6",
    };

    /// <summary>Color de marca para texto, sobre el fondo de la ventana.</summary>
    public static IBrush Text(bool dark) => dark ? DarkText : LightText;

    /// <summary>El logo como dibujo vectorial, en unidades de 0 a 64.</summary>
    public static DrawingGroup CreateDrawing()
    {
        var tile = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(TileTop, 0), new GradientStop(TileBottom, 1) },
        };
        var group = new DrawingGroup();
        foreach (var (path, part) in Shapes)
        {
            var geometry = Geometry.Parse(path);
            var (fill, stroke, _) = Style(part);
            group.Children.Add(part == Part.Window
                // La ventana deja ver la teja, con su degradado, como en el SVG.
                ? new DrawingGroup
                {
                    ClipGeometry = geometry,
                    Children = { new GeometryDrawing { Geometry = Geometry.Parse(TilePath), Brush = tile } },
                }
                : new GeometryDrawing
                {
                    Geometry = geometry,
                    Brush = part == Part.Tile ? tile : fill ? Brushes.White : null,
                    Pen = stroke > 0
                        ? new Pen(Brushes.White, stroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round)
                        : null,
                });
        }

        return group;
    }

    /// <summary>El logo en un mapa de bits; con estado, añade la insignia de la bandeja abajo a la derecha.</summary>
    public static RenderTargetBitmap Render(int size, HealthStatus? status = null)
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(size, size));
        using var context = bitmap.CreateDrawingContext();
        using (context.PushTransform(Matrix.CreateScale(size / 64.0, size / 64.0)))
        {
            CreateDrawing().Draw(context);
            if (status is { } s)
            {
                context.DrawEllipse(StatusColors.Badge(s), new Pen(Brushes.White, 3), new Point(46, 46), 17, 17);
                context.DrawGeometry(
                    null,
                    new Pen(Brushes.White, 5.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round),
                    Geometry.Parse(Symbols.GetValueOrDefault(s, Symbols[HealthStatus.Unknown])));
            }
        }

        return bitmap;
    }

    public static WindowIcon Icon(int size, HealthStatus? status = null)
    {
        using var bitmap = Render(size, status);
        return new WindowIcon(bitmap);
    }

    /// <summary>El mismo logo en SVG, para el README y el menú de aplicaciones de Linux.</summary>
    public static string Svg()
    {
        var svg = new StringBuilder();
        svg.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 64 64\" width=\"256\" height=\"256\">\n");
        svg.Append("  <title>Atalaya</title>\n");
        svg.Append("  <defs>\n");
        svg.Append("    <linearGradient id=\"teja\" gradientUnits=\"userSpaceOnUse\" x1=\"0\" y1=\"2\" x2=\"0\" y2=\"62\">\n");
        svg.Append($"      <stop offset=\"0\" stop-color=\"{Hex(TileTop)}\"/>\n");
        svg.Append($"      <stop offset=\"1\" stop-color=\"{Hex(TileBottom)}\"/>\n");
        svg.Append("    </linearGradient>\n");
        svg.Append("  </defs>\n");
        foreach (var (path, part) in Shapes)
        {
            var (fill, stroke, round) = Style(part);
            svg.Append($"  <path d=\"{path}\" fill=\"{(part is Part.Tile or Part.Window ? "url(#teja)" : fill ? "#fff" : "none")}\"");
            if (stroke > 0)
                svg.Append(CultureInfo.InvariantCulture,
                    $" stroke=\"#fff\" stroke-width=\"{stroke}\" stroke-{(round ? "linejoin" : "linecap")}=\"round\"");
            svg.Append("/>\n");
        }

        svg.Append("</svg>\n");
        return svg.ToString();
    }

    // Relleno, grosor del trazo y si el trazo solo redondea las esquinas (en lugar de los extremos).
    private static (bool Fill, double Stroke, bool RoundCorners) Style(Part part) => part switch
    {
        Part.RoundedMark => (true, 3, true),
        Part.Leg => (false, 4.5, false),
        Part.Brace => (false, 2.6, false),
        _ => (true, 0, false),
    };

    private static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
}
