namespace Atalaya.Core;

/// <summary>
/// Combina la lectura actual con los eventos guardados, para conservarlos si se borra el registro del sistema.
/// Si falla la lectura actual, el resultado sigue siendo un fallo aunque haya eventos guardados.
/// </summary>
public static class EventHistory
{
    private const string Crashes = "crash";
    private const string Whea = "whea";
    private const int CrashEventId = 1001;

    public static MemoryInput Merge(MemoryInput input, HistoryStore history) => input with
    {
        Baseline = UpdateBaseline(input.Modules, history),
        Tests = Merge(
            input.Tests, HistoryStore.MemoryTestSource, history,
            t => new StoredEvent(t.Time, (int)t.Outcome),
            e => new MemoryTest(e.Time, (MemoryTestOutcome)e.Id)),
        Crashes = Merge(
            input.Crashes, Crashes, history, time => new StoredEvent(time, CrashEventId), e => e.Time),
        WheaEvents = MergeWhea(input.WheaEvents, history),
    };

    public static IReadOnlyList<WheaEvent>? MergeWhea(IReadOnlyList<WheaEvent>? events, HistoryStore history) => Merge(
        events, Whea, history,
        e => new StoredEvent(e.Time, e.Id, e.IsMemory),
        e => new WheaEvent(e.Time, e.Id, e.Flag));

    private static IReadOnlyList<T>? Merge<T>(
        IReadOnlyList<T>? current,
        string source,
        HistoryStore history,
        Func<T, StoredEvent> toStored,
        Func<StoredEvent, T> fromStored)
    {
        if (current is null)
            return null;

        history.SaveEvents(source, current.Select(toStored));
        return [.. history.ReadEvents(source).Select(fromStored)];
    }

    private static IReadOnlyList<MemoryModule>? UpdateBaseline(
        IReadOnlyList<MemoryModule>? modules, HistoryStore history)
    {
        var baseline = history.ReadMemoryBaseline();
        if (modules is not { Count: > 0 })
            return baseline;

        // La referencia solo crece; para reducirla, un administrador debe aceptar el cambio.
        var isComplete = baseline is null
            || (modules.Count >= baseline.Count
                && modules.Sum(m => m.Gigabytes) >= baseline.Sum(m => m.Gigabytes));
        if (!isComplete)
            return baseline;

        if (baseline is null || !modules.SequenceEqual(baseline))
            history.SaveMemoryBaseline(modules);
        return modules;
    }
}
