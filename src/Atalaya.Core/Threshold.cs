using System.Text.Json.Serialization;

namespace Atalaya.Core;

public enum ThresholdOperator
{
    [JsonStringEnumMemberName(">")] Above,
    [JsonStringEnumMemberName(">=")] AtLeast,
    [JsonStringEnumMemberName("<")] Below,
    [JsonStringEnumMemberName("<=")] AtMost,
}

internal static class ThresholdOperatorExtensions
{
    public static string Symbol(this ThresholdOperator value) => value switch
    {
        ThresholdOperator.Above => ">",
        ThresholdOperator.AtLeast => ">=",
        ThresholdOperator.Below => "<",
        ThresholdOperator.AtMost => "<=",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };
}

public enum ThresholdSource
{
    Manufacturer,
    Configuration,
}

public sealed record Threshold(ThresholdOperator Operator, decimal? Warning = null, decimal? Critical = null)
{
    internal bool IsValid =>
        Enum.IsDefined(Operator)
        && (Warning ?? Critical) is not null
        && (Warning is not { } warning
            || Critical is not { } critical
            || (Operator is ThresholdOperator.Above or ThresholdOperator.AtLeast
                ? critical >= warning
                : critical <= warning));

    internal bool IsReached(decimal value, decimal? limit) => limit is { } l && Operator switch
    {
        ThresholdOperator.Above => value > l,
        ThresholdOperator.AtLeast => value >= l,
        ThresholdOperator.Below => value < l,
        ThresholdOperator.AtMost => value <= l,
        _ => throw new InvalidOperationException($"Operador no válido: {Operator}."),
    };
}

public sealed record ThresholdResult(
    HealthStatus Status,
    decimal? Limit = null,
    ThresholdOperator? Operator = null,
    ThresholdSource? Source = null);

public static class ThresholdEvaluator
{
    /// <summary>Aplica el resultado más grave: la configuración no puede relajar el límite del fabricante.</summary>
    public static ThresholdResult Evaluate(decimal value, Threshold? manufacturer, Threshold? configured)
    {
        if (manufacturer is null && configured is null)
            throw new ArgumentException("Sin un umbral no se puede evaluar el valor.");

        (Threshold? Threshold, ThresholdSource Source)[] candidates =
            [(manufacturer, ThresholdSource.Manufacturer), (configured, ThresholdSource.Configuration)];

        foreach (var (threshold, source) in candidates)
        {
            if (threshold is not null && threshold.IsReached(value, threshold.Critical))
                return new(HealthStatus.Critical, threshold.Critical, threshold.Operator, source);
        }

        foreach (var (threshold, source) in candidates)
        {
            if (threshold is not null && threshold.IsReached(value, threshold.Warning))
                return new(HealthStatus.Warning, threshold.Warning, threshold.Operator, source);
        }

        return new(HealthStatus.Ok);
    }
}
