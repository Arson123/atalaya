namespace Atalaya.Core;

/// <summary>Datos de una batería. Null significa que el dato no se pudo leer.</summary>
public sealed record BatteryInput(
    string? Id, decimal? DesignCapacity, decimal? FullChargeCapacity, decimal? CycleCount);

public static class BatteryEvaluator
{
    internal static readonly string[] RequiredMetrics = ["battery.health_percent"];

    /// <param name="batteries">Null si falló la lectura; vacío si se confirmó que no hay batería.</param>
    public static IReadOnlyList<Reading> Evaluate(
        IReadOnlyList<BatteryInput>? batteries,
        DateTimeOffset now,
        string collectorVersion,
        AtalayaConfig config,
        string source = @"root\WMI")
    {
        if (batteries is null)
            return [Reading.Unknown(Context(null), "battery.read", UnknownReason.ReadFailed)];

        return [.. batteries.SelectMany(b => new[] { Health(b), Cycles(b) })];

        ReadingContext Context(string? id) => new("battery", id, null, source, now, collectorVersion);

        Reading Health(BatteryInput battery)
        {
            const string metric = "battery.health_percent";
            // Una batería nueva puede superar su capacidad de diseño, pero no duplicarla.
            return battery is { DesignCapacity: { } design and > 0, FullChargeCapacity: { } full and > 0 }
                && full / design <= 2
                    ? Reading.Measured(
                        Context(battery.Id), metric, Math.Round(full * 100 / design, 1), "%", null, config.ThresholdFor(metric))
                    : Reading.Unknown(Context(battery.Id), metric, UnknownReason.ReadFailed);
        }

        // Cero ciclos significa que el dato no está disponible, no que la batería sea nueva (RF-BAT-04).
        Reading Cycles(BatteryInput battery) => battery.CycleCount switch
        {
            0 => Reading.Unknown(Context(battery.Id), "battery.cycles", UnknownReason.NotSupported),
            > 0 and { } cycles => Reading.Information(Context(battery.Id), "battery.cycles", cycles, "ciclos"),
            _ => Reading.Unknown(Context(battery.Id), "battery.cycles", UnknownReason.ReadFailed),
        };
    }
}
