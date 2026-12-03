namespace Atalaya.Core;

/// <summary>Reglas de CPU para las fuentes de Windows.</summary>
public static class CpuEvaluator
{
    internal static readonly string[] RequiredMetrics = ["whea.18.count", "whea.19.count_1h"];

    internal const string FirmwareLimitMetric = "cpu.firmware_limit.count_1h";

    // No es obligatorio: install.ps1 conserva la configuración instalada, que puede no tenerlo.
    private static readonly Threshold DefaultFirmwareLimit = new(ThresholdOperator.AtLeast, Warning: 3);

    // Windows escribe un evento por cada procesador lógico: los que llegan casi a la vez son un solo episodio.
    private static readonly TimeSpan EpisodeGap = TimeSpan.FromSeconds(60);

    /// <param name="events">Eventos WHEA, o null si no se pudo leer el registro.</param>
    /// <param name="firmwareLimits">Fechas de los eventos 37 de Kernel-Processor-Power, o null si no se pudieron leer.</param>
    public static IReadOnlyList<Reading> Evaluate(
        IReadOnlyList<WheaEvent>? events,
        IReadOnlyList<DateTimeOffset>? firmwareLimits,
        DateTimeOffset now,
        string collectorVersion,
        AtalayaConfig config)
    {
        var context = new ReadingContext("cpu", "cpu", null, "WHEA-Logger", now, collectorVersion);
        var readings = new List<Reading>
        {
            // Windows no ofrece la temperatura real de la CPU sin un driver; la zona térmica ACPI no es equivalente.
            Reading.Unknown(context, "cpu.temperature", UnknownReason.NotSupported),
            // El evento 37 no basta: la CPU también puede frenarse por su cuenta sin que Windows lo registre.
            Reading.Unknown(context, "cpu.throttling", UnknownReason.NoReader),
            EvaluateFirmwareLimits(firmwareLimits, now, collectorVersion, config),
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

    private static Reading EvaluateFirmwareLimits(
        IReadOnlyList<DateTimeOffset>? limits, DateTimeOffset now, string collectorVersion, AtalayaConfig config)
    {
        var context = new ReadingContext("cpu", "cpu", null, "Kernel-Processor-Power", now, collectorVersion);
        if (limits is null)
            return Reading.Unknown(context, FirmwareLimitMetric, UnknownReason.ReadFailed);

        var from = now.AddDays(-config.AlertWindowDays);
        var episodes = new List<WheaEvent>();
        DateTimeOffset? previous = null;
        foreach (var time in limits.Where(t => t >= from).Order())
        {
            if (previous is not { } last || time - last >= EpisodeGap)
                episodes.Add(new(time, 37));
            previous = time;
        }

        return Reading.Measured(
            context, FirmwareLimitMetric, WheaEvents.MaxInOneHour(episodes, from), "episodios", null,
            config.ThresholdFor(FirmwareLimitMetric) ?? DefaultFirmwareLimit,
            "el firmware limitó la velocidad de la CPU por calor, energía o configuración, por ejemplo un plan de "
            + "energía que no use el 100 % del procesador");
    }
}
