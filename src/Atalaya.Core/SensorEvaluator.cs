namespace Atalaya.Core;

/// <summary>Muestra los sensores de la placa que Atalaya aún no puede leer en Windows (RF-SEN-03).</summary>
public static class SensorEvaluator
{
    private static readonly string[] Metrics = ["sensors.fans", "sensors.voltages", "sensors.board_temperature"];

    public static IReadOnlyList<Reading> Evaluate(DateTimeOffset now, string collectorVersion)
    {
        var context = new ReadingContext("sensors", "sensors", null, "sin lector", now, collectorVersion);
        return [.. Metrics.Select(m => Reading.Unknown(context, m, UnknownReason.NoReader))];
    }
}
