namespace Atalaya.Core;

// shortcut: solo contempla las fuentes de Windows; separarlas al añadir Linux (etapa 2).
public static class CpuEvaluator
{
    internal static readonly string[] RequiredMetrics = ["whea.18.count", "whea.19.count_1h"];

    /// <param name="events">Eventos WHEA, o null si no se pudo leer el registro.</param>
    public static IReadOnlyList<Reading> Evaluate(
        IReadOnlyList<WheaEvent>? events, DateTimeOffset now, string collectorVersion, AtalayaConfig config)
    {
        var context = new ReadingContext("cpu", "cpu", null, "WHEA-Logger", now, collectorVersion);
        var readings = new List<Reading>
        {
            // Windows no ofrece la temperatura real de la CPU sin un driver; la zona térmica ACPI no es equivalente.
            Reading.Unknown(context, "cpu.temperature", UnknownReason.NotSupported),
            Reading.Unknown(context, "cpu.throttling", UnknownReason.NoReader),
        };

        if (events is null)
        {
            readings.AddRange(RequiredMetrics.Select(m => Reading.Unknown(context, m, UnknownReason.ReadFailed)));
            return readings;
        }

        var from = now.AddDays(-config.AlertWindowDays);
        var recent = events.Where(e => e.Time >= from).ToList();
        readings.Add(Measured(
            "whea.18.count", recent.Count(e => e.Id == 18),
            $"lo informa el procesador, pero la causa puede ser otra, como la RAM; {MemoryEvaluator.TestAdvice}"));
        readings.Add(Measured("whea.19.count_1h", WheaEvents.MaxInOneHour(recent.Where(e => e.Id == 19), from)));
        readings.Add(Reading.Information(context, "whea.17.count", recent.Count(e => e.Id == 17), "eventos"));
        return readings;

        Reading Measured(string metric, int value, string? detail = null) =>
            Reading.Measured(context, metric, value, "eventos", null, config.ThresholdFor(metric), detail);
    }
}
