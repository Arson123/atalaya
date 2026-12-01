namespace Atalaya.Core;

/// <summary>Contadores de una CPU activa. «No soportado» significa que Linux no ofrece ese contador.</summary>
public sealed record CpuThrottleInput(int Cpu, SourceValue Core, SourceValue Package);

/// <param name="BootId">Identifica el arranque, o null si no se pudo leer.</param>
public sealed record ThrottleInput(string? BootId, IReadOnlyList<CpuThrottleInput> Cpus);

/// <summary>
/// Cuenta las lecturas en las que aumenta algún contador. No suma los contadores, porque el del procesador completo
/// se repite en cada CPU lógica.
/// </summary>
public static class LinuxThrottleEvaluator
{
    internal const string Metric = "cpu.throttling.count_1h";

    private const string EventSource = "throttling";
    private const string LastSetting = "linux.throttling";

    /// <param name="Seen">Última vez que se leyeron los contadores.</param>
    private sealed record Sample(string BootId, DateTimeOffset Seen, Dictionary<string, decimal> Counters);

    /// <param name="input">Null si falló la lectura.</param>
    public static Reading Evaluate(
        ThrottleInput? input,
        DateTimeOffset now,
        string collectorVersion,
        AtalayaConfig config,
        HistoryStore history)
    {
        var context = new ReadingContext("cpu", null, null, "thermal_throttle", now, collectorVersion);
        if (input is not { BootId: { Length: > 0 } bootId, Cpus.Count: > 0 })
            return Unknown(UnknownReason.ReadFailed);

        var saved = history.ReadSetting(LastSetting) ?? "";
        var last = StrictJson.Parse<Sample>(saved);
        // Si pasó el periodo del historial, ya no se esperan esos contadores.
        if (last is not null && now - last.Seen > TimeSpan.FromDays(config.HistoryDays))
            last = null;
        // Los contadores vuelven a empezar con cada arranque.
        var previous = last?.BootId == bootId ? last.Counters : [];

        var counters = new Dictionary<string, decimal>();
        var (failed, compared, decreased, increased, read) = (false, false, false, false, false);
        var values = input.Cpus.SelectMany(
            c => new[] { ($"{c.Cpu}.core", c.Core), ($"{c.Cpu}.package", c.Package) });
        foreach (var (key, value) in values)
        {
            var hasPrevious = previous.TryGetValue(key, out var before);
            if (value.Value is { } count and >= 0)
            {
                read = true;
                counters[key] = count;
                compared |= hasPrevious;
                decreased |= hasPrevious && count < before;
                increased |= hasPrevious && count > before;
            }
            else if (hasPrevious)
            {
                // Se conserva para seguir mostrando el fallo hasta que se pueda leer otra vez.
                failed = true;
                counters[key] = before;
            }
            else
            {
                failed |= !value.IsNotSupported;
            }
        }

        if (!read)
            return Unknown(failed || last is not null ? UnknownReason.ReadFailed : UnknownReason.NotSupported);

        if (increased)
            history.SaveEvents(EventSource, [new(now, 0)]);
        var json = StrictJson.Serialize(new Sample(bootId, LinuxRules.RefreshDaily(last?.Seen, now), counters));
        if (json != saved)
            history.SaveSetting(LastSetting, json);

        var increases = history.ReadEvents(EventSource).Select(e => new WheaEvent(e.Time, e.Id));
        var reading = Reading.Measured(
            context, Metric, WheaEvents.MaxInOneHour(increases, now.AddDays(-config.AlertWindowDays)), "lecturas",
            null, config.ThresholdFor(Metric),
            "la CPU redujo su velocidad por la temperatura; revisa la refrigeración");

        // Un fallo o una comparación nueva impiden el OK, pero no ocultan un Warning.
        return reading.Indicator!.Status != HealthStatus.Ok ? reading
            : failed ? Unknown(UnknownReason.ReadFailed)
            : !compared || decreased ? Unknown(UnknownReason.AwaitingSecondReading)
            : reading;

        Reading Unknown(UnknownReason reason) => Reading.Unknown(context, Metric, reason);
    }
}
