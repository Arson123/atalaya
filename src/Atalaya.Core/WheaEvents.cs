namespace Atalaya.Core;

/// <summary>
/// Windows indica el componente de cada evento: el núcleo del procesador en el 18 y el 19, y la memoria en el 47. En
/// el 17, el componente depende del evento.
/// </summary>
public sealed record WheaEvent(DateTimeOffset Time, int Id);

internal static class WheaEvents
{
    /// <summary>Mayor número de eventos en una hora dentro del periodo, o 0 si no hay ninguno.</summary>
    public static int MaxInOneHour(IEnumerable<WheaEvent> events, DateTimeOffset from)
    {
        var times = events.Where(e => e.Time >= from).Select(e => e.Time).Order().ToList();
        var max = 0;
        var first = 0;
        for (var last = 0; last < times.Count; last++)
        {
            while (times[last] - times[first] > TimeSpan.FromHours(1))
                first++;
            max = Math.Max(max, last - first + 1);
        }

        return max;
    }
}
