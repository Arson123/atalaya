using Atalaya.Core;
using Avalonia.Media;

namespace Atalaya.App;

/// <summary>
/// Colores de estado con contraste WCAG AA en el tema claro y el oscuro. El estado también se muestra siempre con
/// texto e icono, nunca solo con el color.
/// </summary>
internal static class StatusColors
{
    private sealed record Palette(IBrush Badge, IBrush LightSoft, IBrush DarkAccent, IBrush DarkSoft);

    private static readonly Palette Ok = Create("#17753A", "#E6F4EA", "#6DD58C", "#10261A");
    private static readonly Palette Warning = Create("#8A5A00", "#FFF4DC", "#F2B84B", "#2B2210");
    private static readonly Palette Critical = Create("#B3261E", "#FCE8E6", "#F2948A", "#2E1513");
    private static readonly Palette Unknown = Create("#5F6368", "#F1F3F4", "#BDC1C6", "#24262A");

    /// <summary>Fondo de las insignias y del icono de la bandeja, con texto blanco. Es igual en los dos temas.</summary>
    public static IBrush Badge(HealthStatus? status) => For(status).Badge;

    /// <summary>Texto y bordes de color, sobre el fondo de la ventana o de una tarjeta.</summary>
    public static IBrush Accent(HealthStatus? status, bool dark) => dark ? For(status).DarkAccent : For(status).Badge;

    /// <summary>Fondo suave de las tarjetas.</summary>
    public static IBrush Soft(HealthStatus? status, bool dark) => dark ? For(status).DarkSoft : For(status).LightSoft;

    private static Palette For(HealthStatus? status) => status switch
    {
        HealthStatus.Ok => Ok,
        HealthStatus.Warning => Warning,
        HealthStatus.Critical => Critical,
        _ => Unknown,
    };

    private static Palette Create(string badge, string lightSoft, string darkAccent, string darkSoft) =>
        new(Brush.Parse(badge), Brush.Parse(lightSoft), Brush.Parse(darkAccent), Brush.Parse(darkSoft));
}
