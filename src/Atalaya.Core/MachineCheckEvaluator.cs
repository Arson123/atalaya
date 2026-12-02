namespace Atalaya.Core;

public enum MachineCheckKind
{
    Corrected,
    Uncorrected,

    /// <summary>Hubo un error, pero no se pudo saber su gravedad.</summary>
    Unreadable,
}

public sealed record MachineCheckEvent(DateTimeOffset Time, MachineCheckKind Kind);

/// <param name="InvocationId">Arranque actual del servicio rasdaemon, o null si no está activo.</param>
/// <param name="ConfirmsMce">
/// True si ese arranque indicó que escucha los MCE, false si indicó un fallo y null si no se encontró ninguna de las dos
/// cosas.
/// </param>
/// <param name="Events">Null si no se pudo leer el registro.</param>
public sealed record RasdaemonInput(
    string? InvocationId, bool? ConfirmsMce, IReadOnlyList<MachineCheckEvent>? Events);

/// <summary>Errores Machine Check que rasdaemon recibe del procesador.</summary>
public static class MachineCheckEvaluator
{
    private const string EventSource = "machine-check";
    private const string ConfirmedSetting = "rasdaemon.confirmed";
    private const string UncorrectedMetric = "cpu.mce.uncorrected";
    private const string CorrectedMetric = "cpu.mce.corrected_1h";

    /// <param name="input">Null si falló el lector.</param>
    public static IReadOnlyList<Reading> Evaluate(
        RasdaemonInput? input,
        DateTimeOffset now,
        string collectorVersion,
        AtalayaConfig config,
        HistoryStore history)
    {
        var context = new ReadingContext("cpu", null, null, "rasdaemon", now, collectorVersion);
        // El historial conserva los errores aunque se borre el registro.
        if (input?.Events is { } events)
            history.SaveEvents(EventSource, events.Select(e => new StoredEvent(e.Time, (int)e.Kind)));

        var from = now.AddDays(-config.AlertWindowDays);
        var recent = history.ReadEvents(EventSource).Where(e => e.Time >= from).ToList();
        List<Reading> readings =
        [
            Reading.Measured(
                context, UncorrectedMetric, recent.Count(e => e.Id == (int)MachineCheckKind.Uncorrected), "errores",
                null, config.ThresholdFor(UncorrectedMetric),
                $"lo informa el procesador, pero la causa puede ser otra, como la RAM; {LinuxMemoryEvaluator.TestAdvice}"),
            Reading.Measured(
                context, CorrectedMetric,
                WheaEvents.MaxInOneHour(
                    recent.Where(e => e.Id == (int)MachineCheckKind.Corrected).Select(e => new WheaEvent(e.Time, e.Id)),
                    from),
                "errores", null, config.ThresholdFor(CorrectedMetric)),
        ];

        if (recent.Any(e => e.Id == (int)MachineCheckKind.Unreadable))
            readings.Add(Reading.Unknown(context, "cpu.mce.unreadable", UnknownReason.ReadFailed));
        if (!IsListening(input, history))
            readings.Add(Reading.Unknown(context, "cpu.mce.read", UnknownReason.ReadFailed));
        return readings;
    }

    /// <summary>
    /// Que el servicio esté activo no basta: su arranque actual debe confirmar que escucha los MCE. La confirmación se
    /// guarda por si el registro deja de contenerla.
    /// </summary>
    private static bool IsListening(RasdaemonInput? input, HistoryStore history)
    {
        if (input is not { InvocationId: { } id, Events: not null })
            return false;

        var saved = history.ReadSetting(ConfirmedSetting);
        var confirmed = input.ConfirmsMce ?? (saved == id);
        var value = confirmed ? id : "";
        if (saved != value)
            history.SaveSetting(ConfirmedSetting, value);
        return confirmed;
    }
}
