namespace Atalaya.Core;

internal static class KnownReadings
{
    /// <param name="Seen">Última vez que apareció.</param>
    /// <param name="Evaluated">Última vez que tuvo un estado válido, o null si nunca lo tuvo.</param>
    private sealed record KnownReading(
        string Component,
        string StableId,
        string? Model,
        string DataSource,
        string Metric,
        DateTimeOffset Seen,
        DateTimeOffset? Evaluated);

    /// <summary>
    /// Pasa a Unknown los datos que desaparecen o dejan de tener un estado. Deja de esperarlos cuando pasa el periodo
    /// del historial. Solo compara los que tienen un ID fiable.
    /// </summary>
    /// <param name="setting">Nombre con el que se guardan los datos conocidos.</param>
    public static List<Reading> Compare(
        List<Reading> readings,
        string setting,
        DateTimeOffset now,
        string collectorVersion,
        AtalayaConfig config,
        HistoryStore history)
    {
        var maxAge = TimeSpan.FromDays(config.HistoryDays);
        bool IsRecent(DateTimeOffset time) => now - time <= maxAge;

        var saved = history.ReadSetting(setting) ?? "[]";
        var known = new Dictionary<(string, string), KnownReading>();
        foreach (var sensor in StrictJson.Parse<List<KnownReading>>(saved) ?? [])
        {
            if (IsRecent(sensor.Seen))
                known[(sensor.StableId, sensor.Metric)] = sensor;
        }

        var result = new List<Reading>();
        var updated = new List<KnownReading>();
        foreach (var reading in readings)
        {
            if (reading.Context.StableId is not { } id)
            {
                result.Add(reading);
                continue;
            }

            known.Remove((id, reading.Metric), out var previous);
            var lostLimits = reading.Indicator is null && previous?.Evaluated is { } last && IsRecent(last);
            result.Add(lostLimits
                ? Reading.Unknown(reading.Context, reading.Metric, UnknownReason.ReadFailed)
                : reading);

            var isEvaluated = reading.Indicator is { Status: not HealthStatus.Unknown };
            updated.Add(new(
                reading.Context.Component, id, reading.Context.Model, reading.Context.DataSource, reading.Metric,
                LinuxRules.RefreshDaily(previous?.Seen, now),
                isEvaluated ? LinuxRules.RefreshDaily(previous?.Evaluated, now) : previous?.Evaluated));
        }

        foreach (var sensor in known.Values)
        {
            result.Add(Reading.Unknown(
                new(sensor.Component, sensor.StableId, sensor.Model, sensor.DataSource, now, collectorVersion),
                sensor.Metric, UnknownReason.ReadFailed));
            updated.Add(sensor);
        }

        var json = StrictJson.Serialize(updated);
        if (json != saved)
            history.SaveSetting(setting, json);
        return result;
    }
}
