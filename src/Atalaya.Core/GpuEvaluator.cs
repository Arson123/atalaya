namespace Atalaya.Core;

/// <summary>Valor leído, dato no soportado o fallo de lectura. El valor predeterminado es un fallo.</summary>
public readonly record struct GpuValue
{
    private GpuValue(decimal? value, bool isNotSupported)
    {
        Value = value;
        IsNotSupported = isNotSupported;
    }

    public static GpuValue NotSupported { get; } = new(null, true);

    public static GpuValue Failed => default;

    public decimal? Value { get; }

    public bool IsNotSupported { get; }

    internal UnknownReason Reason => IsNotSupported ? UnknownReason.NotSupported : UnknownReason.ReadFailed;

    public static implicit operator GpuValue(decimal value) => new(value, false);
}

public sealed record GpuInput(
    string? Id,
    string? Model,
    GpuValue TemperatureC,
    GpuValue SlowdownC,
    GpuValue ShutdownC,
    GpuValue PowerWatts,
    GpuValue CorrectedEcc,
    GpuValue UncorrectedEcc,
    GpuValue RetiredPages,
    GpuValue RemappedRows,
    GpuValue RemapPending,
    GpuValue RemapFailed,
    GpuValue ClockReasons);

public sealed class GpuEvaluator
{
    internal static readonly string[] RequiredMetrics =
        ["gpu.ecc.dbe", "gpu.ecc.sbe.growth", "gpu.retired_pages.growth", "gpu.remapped_rows.growth"];

    // La propia GPU informa de estos estados; no son umbrales ajustables.
    private static readonly Threshold PendingReportedByDevice = new(ThresholdOperator.Above, Warning: 0);
    private static readonly Threshold FailureReportedByDevice = new(ThresholdOperator.Above, Critical: 0);

    private readonly ReadingContext _context;
    private readonly AtalayaConfig _config;
    private readonly HistoryStore _history;
    private readonly List<Reading> _readings = [];

    private GpuEvaluator(ReadingContext context, AtalayaConfig config, HistoryStore history)
    {
        _context = context;
        _config = config;
        _history = history;
    }

    /// <param name="gpus">GPU NVIDIA; null si falló la lectura y vacío si no hay ninguna.</param>
    /// <param name="otherGpus">Número de GPU de otros fabricantes, que aún no tienen lector.</param>
    public static IReadOnlyList<Reading> Evaluate(
        IReadOnlyList<GpuInput>? gpus,
        int otherGpus,
        DateTimeOffset now,
        string collectorVersion,
        AtalayaConfig config,
        HistoryStore history)
    {
        var readings = new List<Reading>();
        if (gpus is null)
            readings.Add(Reading.Unknown(Context(null, null), "gpu.read", UnknownReason.ReadFailed));

        foreach (var gpu in gpus ?? [])
        {
            var evaluator = new GpuEvaluator(Context(gpu.Id, gpu.Model), config, history);
            evaluator.Evaluate(gpu);
            readings.AddRange(evaluator._readings);
        }

        for (var i = 0; i < otherGpus; i++)
            readings.Add(Reading.Unknown(Context(null, null), "gpu.health", UnknownReason.NoReader));
        return readings;

        ReadingContext Context(string? id, string? model) => new("gpu", id, model, "NVML", now, collectorVersion);
    }

    private void Evaluate(GpuInput gpu)
    {
        EvaluateTemperature(gpu);
        AddInformation("gpu.power_watts", gpu.PowerWatts, "W");
        AddInformation("gpu.clock_reasons", gpu.ClockReasons, null);

        const string doubleBitMetric = "gpu.ecc.dbe";
        if (SaveCounter(doubleBitMetric, doubleBitMetric, gpu.UncorrectedEcc) is { } errors)
        {
            _readings.Add(Reading.Measured(
                _context, doubleBitMetric, errors, "errores", null,
                _config.ThresholdFor(doubleBitMetric, _context.Model)));
        }

        EvaluateGrowth("gpu.ecc.sbe", gpu.CorrectedEcc);
        EvaluateGrowth("gpu.retired_pages", gpu.RetiredPages);
        EvaluateGrowth("gpu.remapped_rows", gpu.RemappedRows);
        EvaluateFlag(
            "gpu.remap_pending", gpu.RemapPending, PendingReportedByDevice,
            "hay que reiniciar la GPU para aplicar la reasignación de memoria");
        EvaluateFlag(
            "gpu.remap_failed", gpu.RemapFailed, FailureReportedByDevice,
            "ejecuta el diagnóstico de NVIDIA: si confirma el fallo, es un criterio para sustituir la GPU");
    }

    private void EvaluateTemperature(GpuInput gpu)
    {
        const string metric = "gpu.temperature";
        const string unit = "°C";
        if (gpu.TemperatureC.Value is not { } degrees)
        {
            AddUnknown(metric, gpu.TemperatureC.Reason);
            return;
        }

        if (degrees is < -40 or > 150)
        {
            AddUnknown(metric);
            return;
        }

        if (gpu.SlowdownC.IsNotSupported && gpu.ShutdownC.IsNotSupported)
        {
            _readings.Add(Reading.Information(_context, metric, degrees, unit));
            return;
        }

        var limits = new Threshold(ThresholdOperator.AtLeast, gpu.SlowdownC.Value, gpu.ShutdownC.Value);
        if (IsUsableLimit(gpu.SlowdownC) && IsUsableLimit(gpu.ShutdownC) && limits.IsValid)
            _readings.Add(Reading.Measured(_context, metric, degrees, unit, limits, null));
        else
            AddUnknown(metric);
    }

    private static bool IsUsableLimit(GpuValue limit) => limit.IsNotSupported || limit.Value is > 0 and <= 150;

    private void EvaluateGrowth(string rawMetric, GpuValue value)
    {
        var growthMetric = $"{rawMetric}.growth";
        if (SaveCounter(rawMetric, growthMetric, value) is null)
            return;

        _readings.Add(GrowthReading.Create(_context, rawMetric, growthMetric, _config, _history));
    }

    private void EvaluateFlag(string metric, GpuValue value, Threshold threshold, string detail)
    {
        if (SaveCounter(metric, metric, value) is { } flag)
            _readings.Add(Reading.Measured(_context, metric, flag, null, threshold, null, detail));
    }

    /// <summary>Guarda el contador. Si no es válido, añade Unknown a la métrica y devuelve null.</summary>
    private decimal? SaveCounter(string rawMetric, string resultMetric, GpuValue value)
    {
        if (value.Value is { } count and >= 0)
        {
            if (_context.StableId is { } id)
                _history.Add(id, rawMetric, new CounterSample(_context.Timestamp, count));
            return count;
        }

        // Un contador que antes se podía leer no puede pasar a «no soportado».
        var wasSeen = _context.StableId is { } seenId && _history.Read(seenId, rawMetric).Count > 0;
        AddUnknown(resultMetric, wasSeen ? UnknownReason.ReadFailed : value.Reason);
        return null;
    }

    private void AddInformation(string metric, GpuValue value, string? unit)
    {
        if (value.Value is { } known and >= 0)
            _readings.Add(Reading.Information(_context, metric, known, unit));
        else
            AddUnknown(metric, value.Reason);
    }

    private void AddUnknown(string metric, UnknownReason reason = UnknownReason.ReadFailed) =>
        _readings.Add(Reading.Unknown(_context, metric, reason));
}
