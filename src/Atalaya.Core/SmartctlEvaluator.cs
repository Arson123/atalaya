using System.Globalization;
using System.Text.Json;

namespace Atalaya.Core;

/// <summary>Evalúa la salida JSON de <c>smartctl -a</c>. Un dato ausente nunca se interpreta como cero.</summary>
public sealed class SmartctlEvaluator
{
    internal static readonly string[] RequiredMetrics =
    [
        "ata.5.raw", "ata.197.raw", "ata.187.growth", "ata.188.growth", "ata.197.growth", "ata.198.growth",
        "ata.199.growth", "nvme.critical_warning", "nvme.percentage_used", "nvme.media_errors.growth",
    ];

    // Nombres de smartctl 7.5 con el mismo significado. Los demás salen en Unknown, aunque usen el mismo ID.
    private static readonly AtaRule[] AtaRules =
    [
        new(5, ["Reallocated_Sector_Ct", "Reallocate_NAND_Blk_Cnt", "Reallocated_Block_Count", "Realloc_Flash_Blocks_Ct"],
            EvaluateRaw: true, EvaluateGrowth: false, Format: RawFormat.FirstOfThree),
        new(187, ["Reported_Uncorrect", "Reported_Uncorr_Errors", "Reported_UE_Counts", "Uncorrectable_Error_Cnt"],
            EvaluateRaw: false, EvaluateGrowth: true),
        new(188, ["Command_Timeout", "Command_Timeouts"], EvaluateRaw: false, EvaluateGrowth: true,
            Format: RawFormat.SumOfThree),
        new(197, ["Current_Pending_Sector", "Pending_Sector_Count"], EvaluateRaw: true, EvaluateGrowth: true),
        new(198, ["Offline_Uncorrectable", "Uncorrectable_Sector_Ct"], EvaluateRaw: false, EvaluateGrowth: true),
        new(199,
            [
                "UDMA_CRC_Error_Count", "CRC_Error_Count", "SATA_CRC_Error_Count", "SATA_CRC_Error",
                "SATA_FIS_CRC_Errors",
            ],
            EvaluateRaw: false, EvaluateGrowth: true, "posible problema de cable o conector, no del disco"),
    ];

    private static readonly string[] CriticalWarningBits =
    [
        "reserva por debajo del umbral",
        "temperatura fuera de los límites",
        "fiabilidad degradada",
        "disco en modo de solo lectura",
        "fallo en el respaldo de la memoria volátil",
        "región de memoria persistente no fiable o de solo lectura",
    ];

    // Un resultado negativo lo informa el propio disco; no es un umbral ajustable.
    private static readonly Threshold ReportedByDevice = new(ThresholdOperator.Above, Critical: 0);

    private readonly JsonElement _root;
    private readonly ReadingContext _context;
    private readonly AtalayaConfig _config;
    private readonly HistoryStore _history;
    private readonly List<Reading> _readings = [];

    private SmartctlEvaluator(JsonElement root, ReadingContext context, AtalayaConfig config, HistoryStore history)
    {
        _root = root;
        _context = context;
        _config = config;
        _history = history;
    }

    public static IReadOnlyList<Reading> Evaluate(
        string json, DateTimeOffset now, string collectorVersion, AtalayaConfig config, HistoryStore history)
    {
        string? firmware = null;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return [Unreadable(null, null)];
        }

        using (document)
        {
            var root = document.RootElement;
            var model = Text(Get(root, "model_name"));
            firmware = Text(Get(root, "firmware_version"));
            var stableId = StableId(root, model);
            var protocol = Text(Get(root, "device", "protocol"));
            if (protocol is not ("ATA" or "NVMe"))
                return [Unreadable(stableId, model)];

            var evaluator = new SmartctlEvaluator(root, Context(stableId, model), config, history);
            evaluator.EvaluateCommon();
            if (protocol == "ATA")
                evaluator.EvaluateAta();
            else
                evaluator.EvaluateNvme();
            return evaluator._readings;
        }

        ReadingContext Context(string? stableId, string? model) =>
            new("disk", stableId, model, "smartctl", now, collectorVersion, firmware);

        Reading Unreadable(string? stableId, string? model) =>
            Reading.Unknown(Context(stableId, model), "disk.read", UnknownReason.ReadFailed);
    }

    private static string? StableId(JsonElement root, string? model)
    {
        if (Text(Get(root, "serial_number")) is { } serial)
            return $"{model}:{serial}";

        return Get(root, "wwn") is { ValueKind: JsonValueKind.Object } wwn ? $"wwn:{wwn.GetRawText()}" : null;
    }

    private void EvaluateCommon()
    {
        AddFailure("smart.failed", Bool(Get(_root, "smart_status", "passed")) is { } passed ? !passed : null);

        // La temperatura es informativa: si el disco no la ofrece, no cambia el estado.
        var temperature = Get(_root, "temperature", "current");
        if (temperature is null)
            AddUnknown("disk.temperature", UnknownReason.NotSupported);
        else if (Number(temperature) is { } degrees and >= -40 and <= 150)
            _readings.Add(Reading.Information(_context, "disk.temperature", degrees, "°C"));
        else
            AddUnknown("disk.temperature");
    }

    private void EvaluateAta()
    {
        var table = Items(Get(_root, "ata_smart_attributes", "table"));
        foreach (var rule in AtaRules)
            EvaluateAtaRule(rule, table);

        EvaluateAtaSelfTest();
    }

    private void EvaluateAtaRule(AtaRule rule, List<JsonElement>? table)
    {
        var rawMetric = $"ata.{rule.Id}.raw";
        var growthMetric = $"ata.{rule.Id}.growth";
        var attributes = table?.Where(a => Number(Get(a, "id")) == rule.Id).ToList() ?? [];
        var value = attributes.Count == 1 ? AtaRaw(attributes[0], rule) : null;

        if (value is not { } raw)
        {
            // Solo se considera no soportado si la tabla es válida y el disco nunca ofreció el atributo.
            var isNotOffered = attributes.Count == 0
                || (attributes.Count == 1 && Text(Get(attributes[0], "name")) == "Not_In_Use");
            var reason = table is { Count: > 0 } && isNotOffered && !WasSeen(rawMetric)
                ? UnknownReason.NotSupported
                : UnknownReason.ReadFailed;
            if (rule.EvaluateRaw)
                AddUnknown(rawMetric, reason);
            if (rule.EvaluateGrowth)
                AddUnknown(growthMetric, reason);
            return;
        }

        Save(rawMetric, raw);
        if (rule.EvaluateRaw)
            AddMeasured(rawMetric, raw);
        else
            _readings.Add(Reading.Information(_context, rawMetric, raw, null));
        if (rule.EvaluateGrowth)
            AddGrowth(rawMetric, growthMetric, rule.GrowthDetail);
    }

    private static decimal? AtaRaw(JsonElement attribute, AtaRule rule)
    {
        var raw = Get(attribute, "raw");
        if (Text(Get(attribute, "name")) is not { } name
            || !rule.Names.Contains(name)
            || Counter(Get(raw, "value")) is not { } value
            || Text(Get(raw, "string")) is not { } text)
        {
            return null;
        }

        if (text == value.ToString(CultureInfo.InvariantCulture))
            return value;

        // El valor de 48 bits puede contener tres contadores de 16. Solo se acepta si coincide con el texto.
        if (value > 0xFFFF_FFFF_FFFF)
            return null;

        var bits = (long)value;
        var (high, middle, low) = (bits >> 32, (bits >> 16) & 0xFFFF, bits & 0xFFFF);
        return rule.Format switch
        {
            RawFormat.FirstOfThree when text == string.Create(
                CultureInfo.InvariantCulture, $"{low} ({high} {middle})") => low,
            // Si crece cualquiera de los tres, también crece la suma.
            RawFormat.SumOfThree when text == string.Create(
                CultureInfo.InvariantCulture, $"{high} {middle} {low}") => high + middle + low,
            _ => null,
        };
    }

    private void EvaluateAtaSelfTest()
    {
        const string metric = "ata.selftest.failed";
        var log = Get(_root, "ata_smart_self_test_log", "standard")
            ?? Get(_root, "ata_smart_self_test_log", "extended");
        if (log is null)
        {
            var unsupported = Bool(Get(_root, "ata_smart_data", "capabilities", "self_tests_supported")) == false;
            AddUnknown(metric, unsupported ? UnknownReason.NotSupported : UnknownReason.ReadFailed);
            return;
        }

        var count = Counter(Get(log, "count"));
        var table = Items(Get(log, "table"));
        if (count == 0)
            AddFailure(metric, false);
        else if (count is null || table is not { Count: > 0 })
            AddUnknown(metric);
        else
            // El primer resultado es el más reciente; las pruebas canceladas no incluyen «passed».
            AddFailure(metric, table.Select(t => Bool(Get(t, "status", "passed"))).FirstOrDefault(p => p is not null) == false);
    }

    private void EvaluateNvme()
    {
        var log = Get(_root, "nvme_smart_health_information_log");

        if (Counter(Get(log, "critical_warning")) is { } warning and <= byte.MaxValue)
            AddMeasured("nvme.critical_warning", warning, detail: DescribeCriticalWarning((int)warning));
        else
            AddUnknown("nvme.critical_warning");

        if (Counter(Get(log, "available_spare")) is { } spare and <= 100
            && Counter(Get(log, "available_spare_threshold")) is { } limit and <= 100)
        {
            _readings.Add(Reading.Measured(
                _context, "nvme.available_spare", spare, "%", new Threshold(ThresholdOperator.AtMost, Critical: limit), null));
        }
        else
        {
            AddUnknown("nvme.available_spare");
        }

        if (Counter(Get(log, "percentage_used")) is { } used and <= byte.MaxValue)
            AddMeasured("nvme.percentage_used", used, "%");
        else
            AddUnknown("nvme.percentage_used");

        if (Counter(Get(log, "media_errors")) is { } errors)
        {
            Save("nvme.media_errors", errors);
            AddGrowth("nvme.media_errors", "nvme.media_errors.growth");
        }
        else
        {
            AddUnknown("nvme.media_errors.growth");
        }

        AddInformation("nvme.unsafe_shutdowns", Counter(Get(log, "unsafe_shutdowns")));
        AddInformation("nvme.error_log_entries", Counter(Get(log, "num_err_log_entries")));
        EvaluateNvmeSelfTest();
    }

    private static string DescribeCriticalWarning(int value) => string.Join(", ",
        Enumerable.Range(0, 8)
            .Where(bit => (value & (1 << bit)) != 0)
            .Select(bit => bit < CriticalWarningBits.Length ? CriticalWarningBits[bit] : $"bit {bit} desconocido"));

    private void EvaluateNvmeSelfTest()
    {
        const string metric = "nvme.selftest.failed";
        var log = Get(_root, "nvme_self_test_log");
        var tableElement = Get(log, "table");
        var results = Items(tableElement)?.Select(t => Counter(Get(t, "self_test_result", "value"))).ToList();

        // Sin pruebas registradas puede faltar la tabla, pero la operación actual confirma que se leyó el registro.
        if (tableElement is null && Get(log, "current_self_test_operation") is not null)
            AddFailure(metric, false);
        else if (results is null || results.Contains(null))
            AddUnknown(metric);
        else
            // 0 = correcta; 5, 6 y 7 = fallida; el resto son cancelaciones.
            AddFailure(metric, results.FirstOrDefault(r => r is 0 or 5 or 6 or 7) is 5 or 6 or 7);
    }

    private bool WasSeen(string metric) =>
        _context.StableId is { } id && _history.Read(id, metric).Count > 0;

    private void Save(string metric, decimal value)
    {
        if (_context.StableId is { } id)
            _history.Add(id, metric, new CounterSample(_context.Timestamp, value));
    }

    private void AddGrowth(string rawMetric, string growthMetric, string? detail = null) =>
        _readings.Add(GrowthReading.Create(_context, rawMetric, growthMetric, _config, _history, detail));

    private void AddMeasured(string metric, decimal value, string? unit = null, string? detail = null) =>
        _readings.Add(Reading.Measured(
            _context, metric, value, unit, null, _config.ThresholdFor(metric, _context.Model), detail));

    private void AddFailure(string metric, bool? failed)
    {
        if (failed is { } value)
            _readings.Add(Reading.Measured(_context, metric, value ? 1 : 0, null, ReportedByDevice, null));
        else
            AddUnknown(metric);
    }

    private void AddInformation(string metric, decimal? value)
    {
        if (value is { } known)
            _readings.Add(Reading.Information(_context, metric, known, null));
        else
            AddUnknown(metric);
    }

    private void AddUnknown(string metric, UnknownReason reason = UnknownReason.ReadFailed) =>
        _readings.Add(Reading.Unknown(_context, metric, reason));

    private static JsonElement? Get(JsonElement? element, params ReadOnlySpan<string> path)
    {
        foreach (var name in path)
        {
            if (element is not { ValueKind: JsonValueKind.Object } parent || !parent.TryGetProperty(name, out var child))
                return null;
            element = child;
        }

        return element;
    }

    private static List<JsonElement>? Items(JsonElement? element) =>
        element is { ValueKind: JsonValueKind.Array } array ? [.. array.EnumerateArray()] : null;

    private static string? Text(JsonElement? element) =>
        element is { ValueKind: JsonValueKind.String } text && !string.IsNullOrWhiteSpace(text.GetString())
            ? text.GetString()!.Trim()
            : null;

    private static bool? Bool(JsonElement? element) =>
        element is { ValueKind: JsonValueKind.True or JsonValueKind.False } value ? value.GetBoolean() : null;

    private static decimal? Number(JsonElement? element) =>
        element is { ValueKind: JsonValueKind.Number } number && number.TryGetDecimal(out var value) ? value : null;

    private static decimal? Counter(JsonElement? element) =>
        Number(element) is { } value && value >= 0 && value == decimal.Truncate(value) ? value : null;

    /// <summary>Formatos de smartctl que combinan varios contadores: raw16(raw16) y raw16.</summary>
    private enum RawFormat
    {
        Single,
        FirstOfThree,
        SumOfThree,
    }

    private sealed record AtaRule(
        int Id,
        string[] Names,
        bool EvaluateRaw,
        bool EvaluateGrowth,
        string? GrowthDetail = null,
        RawFormat Format = RawFormat.Single);
}
