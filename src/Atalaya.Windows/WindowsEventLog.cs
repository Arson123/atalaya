using System.Diagnostics.Eventing.Reader;

namespace Atalaya.Windows;

public sealed record WindowsEvent(DateTimeOffset Time, int Id);

public static class WindowsEventLog
{
    /// <summary>Devuelve los eventos, o null si no se pudo leer el registro. Una lista vacía es una lectura válida.</summary>
    public static IReadOnlyList<WindowsEvent>? Read(string provider, int[] ids, string logName = "System")
    {
        try
        {
            using var reader = new EventLogReader(CreateQuery(provider, ids, logName));
            var events = new List<WindowsEvent>();
            while (reader.ReadEvent() is { } record)
            {
                using (record)
                {
                    // Un evento sin fecha no se puede evaluar; ignorarlo podría ocultar un fallo.
                    if (record.TimeCreated is not { } time)
                        return null;
                    events.Add(new(time, record.Id));
                }
            }

            return events;
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static EventLogQuery CreateQuery(string provider, int[] ids, string logName)
    {
        var idFilter = string.Join(" or ", ids.Select(id => $"EventID={id}"));
        return new EventLogQuery(
            logName, PathType.LogName, $"*[System[Provider[@Name='{provider}'] and ({idFilter})]]");
    }
}
