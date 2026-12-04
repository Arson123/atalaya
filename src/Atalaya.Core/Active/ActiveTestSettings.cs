using System.Globalization;

namespace Atalaya.Core.Active;

/// <summary>Pruebas activas (RF-ACT-01): desactivadas por defecto; cada prueba debe estar permitida por su nombre.</summary>
public sealed record ActiveTestSettings(
    bool Enabled = false, IReadOnlyList<string>? Allowed = null, MaintenanceWindow? MaintenanceWindow = null)
{
    public bool Allows(string testId) => Enabled && (Allowed ?? []).Contains(testId);

    internal string? FindProblem() => MaintenanceWindow?.FindProblem();
}

/// <summary>Ventana de mantenimiento en la hora local del equipo. Puede cruzar la medianoche.</summary>
/// <param name="Days">Días en inglés, como «saturday»: el día en que empieza la ventana.</param>
/// <param name="Start">Hora de inicio, «HH:mm».</param>
/// <param name="End">Hora de fin, «HH:mm», sin incluir.</param>
public sealed record MaintenanceWindow(IReadOnlyList<string> Days, string Start, string End)
{
    public bool Contains(DateTime local)
    {
        if (FindProblem() is not null)
            return false;

        var days = Days.Select(d => Enum.Parse<DayOfWeek>(d, ignoreCase: true)).ToHashSet();
        var start = Time(Start);
        var end = Time(End);
        var now = TimeOnly.FromDateTime(local);
        return start < end
            ? days.Contains(local.DayOfWeek) && now >= start && now < end
            // Cruza la medianoche: la madrugada pertenece a la ventana del día anterior.
            : (days.Contains(local.DayOfWeek) && now >= start) || (days.Contains(local.AddDays(-1).DayOfWeek) && now < end);
    }

    /// <summary>Cuándo termina la ventana en curso, o null si ahora no hay ninguna.</summary>
    public DateTime? EndOf(DateTime local)
    {
        if (!Contains(local))
            return null;

        var end = local.Date + Time(End).ToTimeSpan();
        return end > local ? end : end.AddDays(1);
    }

    internal string? FindProblem()
    {
        if (Days is null || Days.Count == 0
            || Days.Any(d => !Enum.TryParse<DayOfWeek>(d, ignoreCase: true, out _) || int.TryParse(d, out _)))
        {
            return "activeTests.maintenanceWindow.days debe tener días en inglés, como «saturday».";
        }

        return !TimeOnly.TryParseExact(Start, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
            || !TimeOnly.TryParseExact(End, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end)
            || start == end
                ? "activeTests.maintenanceWindow necesita start y end distintos, en formato HH:mm."
                : null;
    }

    private static TimeOnly Time(string text) => TimeOnly.ParseExact(text, "HH:mm", CultureInfo.InvariantCulture);
}
