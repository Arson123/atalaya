using System.Text.Json;
using System.Text.Json.Serialization;

namespace Atalaya.Core;

public sealed record AtalayaConfig(
    int FastIntervalSeconds,
    int SmartIntervalSeconds,
    int HistoryDays,
    int AlertWindowDays,
    int StandbyMaxAgeHours,
    int UnknownAlertCycles,
    int RecoveryCycles,
    int MemoryTestValidDays,
    int CrashWindowDays,
    Dictionary<string, Threshold> Thresholds,
    Dictionary<string, Dictionary<string, Threshold>> ModelThresholds,
    Dictionary<string, decimal> ExpectedLinkMbps,
    BmcSettings? Bmc = null,
    bool ExportMetrics = false,
    ConsoleSettings? Console = null,
    Active.ActiveTestSettings? ActiveTests = null)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        Converters = { new JsonStringEnumConverter<ThresholdOperator>(allowIntegerValues: false) },
    };

    /// <param name="systemMetrics">Umbrales obligatorios del sistema. Si es null, se usan los de Windows.</param>
    public static AtalayaConfig Parse(string json, IReadOnlyList<string>? systemMetrics = null)
    {
        AtalayaConfig? config;
        try
        {
            config = JsonSerializer.Deserialize<AtalayaConfig>(json, Options);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"Configuración no válida: {e.Message}", e);
        }

        var problem = config is null ? "está vacía." : config.FindProblem(systemMetrics ?? WindowsRules.RequiredMetrics);
        return problem is null
            ? config!
            : throw new InvalidDataException($"Configuración no válida: {problem}");
    }

    public Threshold? ThresholdFor(string metric, string? model = null) =>
        model is not null
        && ModelThresholds.TryGetValue(model, out var overrides)
        && overrides.TryGetValue(metric, out var threshold)
            ? threshold
            : Thresholds.GetValueOrDefault(metric);

    private string? FindProblem(IReadOnlyList<string> systemMetrics)
    {
        if (FastIntervalSeconds is < 10 or > 60)
            return "fastIntervalSeconds debe estar entre 10 y 60.";
        if (SmartIntervalSeconds is < 1800 or > 86400)
            return "smartIntervalSeconds debe estar entre 1800 y 86400.";
        if (AlertWindowDays < 1 || StandbyMaxAgeHours < 1 || UnknownAlertCycles < 1
            || RecoveryCycles < 1 || MemoryTestValidDays < 1 || CrashWindowDays < 1)
            return "los plazos y ciclos deben ser mayores que 0.";
        if (HistoryDays < Math.Max(AlertWindowDays, CrashWindowDays))
            return "historyDays debe cubrir alertWindowDays y crashWindowDays.";
        if (Thresholds.Count == 0)
            return "thresholds no puede estar vacío.";
        string[] required =
        [
            .. SmartctlEvaluator.RequiredMetrics, .. systemMetrics,
            .. NetworkEvaluator.RequiredMetrics, .. BatteryEvaluator.RequiredMetrics, .. GpuEvaluator.RequiredMetrics,
            .. WindowsDiskEvaluator.RequiredMetrics,
        ];
        if (required.FirstOrDefault(m => !Thresholds.ContainsKey(m)) is { } missing)
            return $"falta el umbral de '{missing}'.";

        if (Bmc?.FindProblem() is { } bmcProblem)
            return bmcProblem;
        if (Console?.FindProblem() is { } consoleProblem)
            return consoleProblem;
        if (ActiveTests?.FindProblem() is { } activeProblem)
            return activeProblem;
        if (ExpectedLinkMbps.Any(e => e.Value <= 0))
            return "las velocidades de expectedLinkMbps deben ser mayores que 0.";

        // System.Text.Json no comprueba los valores null dentro de los diccionarios.
        foreach (var (metric, threshold) in Thresholds)
        {
            if (threshold is null || !threshold.IsValid)
                return $"el umbral de '{metric}' no es válido.";
        }

        foreach (var (model, overrides) in ModelThresholds)
        {
            if (overrides is null)
                return $"los umbrales del modelo '{model}' no son válidos.";

            foreach (var (metric, threshold) in overrides)
            {
                // La temperatura de la CPU no tiene un límite común: cada modelo tiene su máximo.
                if (!Thresholds.ContainsKey(metric) && metric != LinuxSensorEvaluator.CpuTemperature)
                    return $"la métrica '{metric}' del modelo '{model}' no existe en thresholds.";
                if (threshold is null || !threshold.IsValid)
                    return $"el umbral de '{metric}' para el modelo '{model}' no es válido.";
            }
        }

        return null;
    }
}
