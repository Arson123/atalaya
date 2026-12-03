using System.Globalization;
using Atalaya.Core;

namespace Atalaya.App;

/// <summary>Recuerda qué avisos ya se mostraron, incluso después de reiniciar la app.</summary>
public sealed class AlertInbox(string path)
{
    private long _lastShown = ReadLastShown(path);

    /// <summary>Devuelve los avisos que aún no se han mostrado. Siguen pendientes hasta llamar a MarkShown.</summary>
    public IReadOnlyList<SnapshotAlert> Pending(IReadOnlyList<SnapshotAlert> alerts)
    {
        // Si todos los números son menores, el historial del servicio empezó de nuevo.
        if (alerts.Count > 0 && alerts.Max(a => a.Id) < _lastShown)
            _lastShown = 0;
        return [.. alerts.Where(a => a.Id > _lastShown)];
    }

    public void MarkShown(IReadOnlyList<SnapshotAlert> alerts)
    {
        if (alerts.Count == 0)
            return;

        _lastShown = alerts.Max(a => a.Id);
        try
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
                Directory.CreateDirectory(directory);
            File.WriteAllText(path, _lastShown.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Si no se puede guardar, el aviso podría repetirse al reiniciar la app, pero no se pierde.
        }
    }

    private static long ReadLastShown(string path)
    {
        try
        {
            return long.TryParse(
                File.ReadAllText(path), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}

public static class NotificationText
{
    // Límites de Windows, sin contar el carácter final.
    public const int MaxTitle = 63;
    public const int MaxText = 255;

    public static (string Title, string Text) Create(IReadOnlyList<SnapshotAlert> alerts)
    {
        var worst = alerts.MinBy(a => a.Severity switch
        {
            HealthStatus.Critical => 0,
            HealthStatus.Warning => 1,
            _ => 2,
        }) ?? throw new ArgumentException("No hay avisos.", nameof(alerts));

        var summary = $"{Labels.Status(worst.Severity)} en {Labels.Component(worst.Component)}";
        return alerts.Count == 1
            ? (Shorten($"Atalaya: {char.ToLowerInvariant(summary[0])}{summary[1..]}", MaxTitle), Shorten(worst.Explanation, MaxText))
            : (Shorten($"Atalaya: {alerts.Count} avisos nuevos", MaxTitle),
                Shorten($"{summary}: {worst.Explanation}", MaxText));
    }

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}
