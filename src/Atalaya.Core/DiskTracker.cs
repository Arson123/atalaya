namespace Atalaya.Core;

/// <summary>
/// Combina las lecturas de smartctl y de Windows. Un disco sin datos SMART nunca sale en OK solo porque Windows lo
/// considere sano.
/// </summary>
/// <param name="reportsSystemHealth">Si el sistema da su propio estado de los discos, como Windows.</param>
public sealed class DiskTracker(
    AtalayaConfig config,
    HistoryStore history,
    string collectorVersion,
    bool reportsSystemHealth = true,
    string systemName = "Windows")
{
    private const string ReadMetric = "disk.read";

    /// <param name="smart">Resultados de smartctl; null si falló la detección.</param>
    /// <param name="windows">Discos según Windows; null si falló la consulta.</param>
    public IReadOnlyList<Reading> Evaluate(
        IReadOnlyList<SmartctlResult>? smart, IReadOnlyList<WindowsDiskInput>? windows, DateTimeOffset now)
    {
        var readings = new List<Reading>();
        var read = new List<SmartDisk>();
        foreach (var result in smart ?? [])
        {
            if (result.Json is null)
                continue;

            var evaluated = SmartctlEvaluator.Evaluate(result.Json, now, collectorVersion, config, history);
            readings.AddRange(evaluated);
            read.Add(new(evaluated[0].Context, evaluated, result.Json));
        }

        var standby = smart?.Count(r => r.Outcome == SmartctlOutcome.Standby) ?? 0;
        var failed = smart?.Count(r => r.Outcome != SmartctlOutcome.Standby && r.Json is null) ?? 0;
        var missing = FindMissing(read, windows ?? []);
        var withoutId = read.Any(d => d.Context.StableId is null);

        // Solo se sabe qué disco está en reposo si todos los que faltan lo están.
        var canIdentify = standby == missing.Count && failed == 0 && !withoutId;
        foreach (var disk in missing)
        {
            if (!canIdentify)
                readings.Add(Unreadable(disk.Id, disk.Model, now));
            else if (LastReading(disk.Id, now) is { } last)
                readings.AddRange(last);
            else
                readings.Add(Unreadable(disk.Id, disk.Model, now, UnknownReason.Standby));
        }

        // Resultados sin leer que no corresponden a ningún disco de Windows.
        for (var extra = standby + failed - missing.Count; extra > 0; extra--)
            readings.Add(Unreadable(null, null, now));
        if (smart is null && missing.Count == 0)
            readings.Add(Unreadable(null, null, now));

        if (reportsSystemHealth)
            readings.AddRange(WindowsDiskEvaluator.Evaluate(windows, now, collectorVersion, config));
        if (windows is not null)
            AddDisconnected(readings, windows, now);
        return readings;
    }

    /// <summary>Devuelve los discos de Windows sin lectura de smartctl y guarda las lecturas identificadas.</summary>
    private List<WindowsDiskInput> FindMissing(List<SmartDisk> read, IReadOnlyList<WindowsDiskInput> windows)
    {
        var available = new List<SmartDisk>(read);
        var missing = new List<WindowsDiskInput>();
        foreach (var disk in windows)
        {
            var match = disk.Id is null ? null : available.Find(d => d.Context.StableId == disk.Id);
            if (match is null)
            {
                missing.Add(disk);
                continue;
            }

            available.Remove(match);
            if (match.Readings.All(r => r.Metric != ReadMetric))
                history.SaveSmartJson(disk.Id!, match.Context.Timestamp, match.Json);
        }

        // Windows puede mostrar la serie en otro formato. El modelo permite emparejar el disco, pero no reutilizar
        // su lectura: dos discos del mismo modelo podrían confundirse.
        missing.RemoveAll(disk =>
            disk.Model is not null
            && available.Find(d =>
                string.Equals(d.Context.Model, disk.Model, StringComparison.OrdinalIgnoreCase)) is { } sameModel
            && available.Remove(sameModel));
        return missing;
    }

    private IReadOnlyList<Reading>? LastReading(string? id, DateTimeOffset now)
    {
        if (id is null
            || history.ReadSmartJson(id) is not var (time, json)
            || now - time > TimeSpan.FromHours(config.StandbyMaxAgeHours))
        {
            return null;
        }

        // Con su fecha original, reemplaza las mismas lecturas del historial: no cuenta como otra medición.
        var readings = SmartctlEvaluator.Evaluate(json, time, collectorVersion, config, history);
        return readings.All(r => r.Context.StableId == id && r.Metric != ReadMetric) ? readings : null;
    }

    private void AddDisconnected(
        List<Reading> readings, IReadOnlyList<WindowsDiskInput> windows, DateTimeOffset now)
    {
        history.SaveKnownDisks(windows);
        foreach (var disk in history.ReadKnownDisks())
        {
            if (windows.Any(w => w.Id == disk.Id))
                continue;

            // Un disco externo se puede retirar; si falta uno interno, no se oculta.
            readings.Add(disk.IsExternal == true
                ? Reading.Information(Context(disk.Id, disk.Model, now), "disk.connected", 0, null)
                : Unreadable(disk.Id, disk.Model, now));
        }
    }

    private Reading Unreadable(
        string? id, string? model, DateTimeOffset now, UnknownReason reason = UnknownReason.ReadFailed) =>
        Reading.Unknown(Context(id, model, now), ReadMetric, reason);

    private ReadingContext Context(string? id, string? model, DateTimeOffset now) =>
        new("disk", id, model, $"smartctl y {systemName}", now, collectorVersion);

    private sealed record SmartDisk(ReadingContext Context, IReadOnlyList<Reading> Readings, string Json);
}
