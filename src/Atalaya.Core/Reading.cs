using System.Globalization;

namespace Atalaya.Core;

public sealed record ReadingContext(
    string Component,
    string? StableId,
    string? Model,
    string DataSource,
    DateTimeOffset Timestamp,
    string CollectorVersion,
    string? Firmware = null);

public sealed record Reading
{
    private Reading(ReadingContext context, string metric, Indicator? indicator)
    {
        Context = context;
        Metric = metric;
        Indicator = indicator;
    }

    public ReadingContext Context { get; }

    public string Metric { get; }

    /// <summary>Identifica la alerta de esta lectura.</summary>
    internal (string Id, string Metric) Key => (Context.StableId ?? Context.Component, Metric);

    public decimal? Value { get; private init; }

    public string? Unit { get; private init; }

    public Threshold? ManufacturerThreshold { get; private init; }

    public Threshold? ConfiguredThreshold { get; private init; }

    /// <summary>Es null en los datos informativos, que no cambian el estado ni la cobertura.</summary>
    public Indicator? Indicator { get; private init; }

    /// <summary>Conserva el estado y el motivo; solo cambia cómo cuenta en el resumen (RG-04).</summary>
    internal Reading ProtectedByRedundancy() =>
        this with { Indicator = Indicator! with { IsProtectedByRedundancy = true } };

    /// <summary>Motivo del estado; es null si el estado es OK o el dato es informativo.</summary>
    public string? Explanation { get; private init; }

    public static Reading Measured(
        ReadingContext context,
        string metric,
        decimal value,
        string? unit,
        Threshold? manufacturer,
        Threshold? configured,
        string? detail = null)
    {
        var result = ThresholdEvaluator.Evaluate(value, manufacturer, configured);
        return new Reading(context, metric, new Indicator(result.Status))
        {
            Value = value,
            Unit = unit,
            ManufacturerThreshold = manufacturer,
            ConfiguredThreshold = configured,
            Explanation = result.Status == HealthStatus.Ok
                ? null
                : Explain(context, metric, value, unit, result) + (detail is null ? "" : $"; {detail}"),
        };
    }

    /// <summary>Estado que informa el propio dispositivo, sin compararlo con un límite.</summary>
    /// <param name="value">Null si no se pudo leer el valor.</param>
    public static Reading Reported(
        ReadingContext context,
        string metric,
        HealthStatus status,
        decimal? value,
        string? unit,
        string cause,
        string? detail = null) =>
        new(context, metric, new Indicator(status))
        {
            Value = value,
            Unit = unit,
            Explanation = status == HealthStatus.Ok
                ? null
                : $"{metric}: {cause}; fuente: {context.DataSource}" + (detail is null ? "" : $"; {detail}"),
        };

    public static Reading Information(ReadingContext context, string metric, decimal value, string? unit) =>
        new(context, metric, null) { Value = value, Unit = unit };

    public static Reading Unknown(
        ReadingContext context, string metric, UnknownReason reason, string? detail = null) =>
        new(context, metric, new Indicator(HealthStatus.Unknown, reason))
        {
            Explanation = $"{metric}: {Describe(reason)}; fuente: {context.DataSource}"
                + (detail is null ? "" : $"; {detail}"),
        };

    private static string Explain(
        ReadingContext context, string metric, decimal value, string? unit, ThresholdResult result)
    {
        var symbol = result.Operator?.Symbol()
            ?? throw new InvalidOperationException("Falta el operador del umbral.");
        var origin = result.Source == ThresholdSource.Manufacturer ? "fabricante" : "configuración";
        // G29 quita los ceros sobrantes de los decimales que devuelve SQLite.
        var measured = string.Create(CultureInfo.InvariantCulture, $"{metric} = {value:G29} {unit}").TrimEnd();

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{measured}; límite: {symbol} {result.Limit:G29} ({origin}); fuente: {context.DataSource}");
    }

    private static string Describe(UnknownReason reason) => reason switch
    {
        UnknownReason.ReadFailed => "no se pudo leer",
        UnknownReason.NotSupported => "el hardware o el sistema no ofrece este dato",
        UnknownReason.NoReader => "sin vigilancia en esta versión",
        UnknownReason.AwaitingSecondReading => "falta una segunda lectura para comparar",
        UnknownReason.MemoryTestMissing => "no hay ninguna prueba de memoria",
        UnknownReason.MemoryTestExpired => "la prueba de memoria venció",
        UnknownReason.VirtualMachine => "el hardware de una máquina virtual no es real",
        UnknownReason.Standby => "el disco está en reposo y no hay una lectura reciente; se leerá cuando se active",
        _ => throw new ArgumentOutOfRangeException(nameof(reason)),
    };
}
