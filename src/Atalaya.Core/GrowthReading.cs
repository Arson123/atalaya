namespace Atalaya.Core;

internal static class GrowthReading
{
    /// <summary>Evalúa el crecimiento de un contador cuya lectura actual ya está en el historial.</summary>
    public static Reading Create(
        ReadingContext context,
        string rawMetric,
        string growthMetric,
        AtalayaConfig config,
        HistoryStore history,
        string? detail = null)
    {
        if (context.StableId is not { } id)
            return Reading.Unknown(context, growthMetric, UnknownReason.ReadFailed);

        var from = context.Timestamp.AddDays(-config.AlertWindowDays);
        return CounterGrowth.Since(history.Read(id, rawMetric), from) is { } growth
            ? Reading.Measured(
                context, growthMetric, growth, null, null, config.ThresholdFor(growthMetric, context.Model), detail)
            : Reading.Unknown(context, growthMetric, UnknownReason.AwaitingSecondReading);
    }
}
