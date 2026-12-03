using System.Text.RegularExpressions;

namespace Atalaya.Core;

public enum SensorKind
{
    Temperature,
    Fan,
    Voltage,
}

/// <param name="Label">Null si el chip no da una etiqueta o no se pudo leer.</param>
/// <param name="Values">
/// Datos que ofrece el chip, con el nombre de Linux sin el canal (por ejemplo, «input» o «max_alarm»). Los valores y
/// límites están en °C, RPM o V.
/// </param>
public sealed record SensorInput(
    SensorKind Kind, int Channel, string? Label, Dictionary<string, SourceValue> Values);

/// <param name="Name">Null si no se pudo leer.</param>
/// <param name="Address">Dirección física, o null si puede cambiar entre arranques.</param>
/// <param name="Sensors">Null si no se pudieron leer.</param>
/// <param name="CpuModel">Solo en los chips de la CPU: su nombre, para buscar sus límites. Null si no se pudo leer.</param>
public sealed record SensorChipInput(
    string? Name, string? Address, IReadOnlyList<SensorInput>? Sensors, string? CpuModel = null);

/// <summary>Reglas para los sensores de <c>hwmon</c>. Los límites y las alarmas son los del propio chip.</summary>
// shortcut: un núcleo que se apaga a mano sale en Unknown porque Linux quita su sensor; consultar qué CPU están
// activas si esto causa falsas alertas.
// shortcut: no distingue un canal desactivado («enable» = 0) de un fallo y lo muestra como Unknown; leer «enable» si
// aparece en equipos reales.
public sealed partial class LinuxSensorEvaluator
{
    private const string Source = "hwmon";
    private const string Intel = "coretemp";
    private const string Amd = "k10temp";
    internal const string CpuTemperature = "cpu.temperature";
    private const string CpuControl = "cpu.control";
    private const string CpuRead = $"{CpuTemperature}.read";
    private const string SensorsRead = "sensors.read";

    // Los discos y las GPU tienen sus propios lectores.
    private static readonly string[] ExcludedChips = ["nvme", "drivetemp", "amdgpu", "radeon", "nouveau"];

    private static readonly HealthStatus[] MostSevereFirst =
        [HealthStatus.Critical, HealthStatus.Warning, HealthStatus.Unknown, HealthStatus.Ok];

    private readonly DateTimeOffset _now;
    private readonly string _collectorVersion;
    private readonly AtalayaConfig _config;
    private readonly List<Reading> _readings = [];
    private readonly List<Reading> _unconfiguredAlarms = [];
    private string? _cpuModel;

    // Cuántas veces aparece cada métrica de los chips sin una dirección fiable.
    private readonly Dictionary<string, int> _withoutAddress = [];

    private LinuxSensorEvaluator(DateTimeOffset now, string collectorVersion, AtalayaConfig config)
    {
        _now = now;
        _collectorVersion = collectorVersion;
        _config = config;
    }

    /// <param name="chips">Null si falló la lectura de la lista; vacío si Linux no ofrece ningún chip.</param>
    public static IReadOnlyList<Reading> Evaluate(
        IReadOnlyList<SensorChipInput>? chips,
        DateTimeOffset now,
        string collectorVersion,
        AtalayaConfig config,
        HistoryStore history)
    {
        var evaluator = new LinuxSensorEvaluator(now, collectorVersion, config);
        if (chips is null)
        {
            evaluator.AddFailure("cpu", CpuRead);
            evaluator.AddFailure("sensors", SensorsRead);
            return evaluator._readings;
        }

        foreach (var chip in chips.Where(c => !ExcludedChips.Contains(c.Name)))
            evaluator.Evaluate(chip);

        return
        [
            .. evaluator.AddSummaries(KnownReadings.Compare(
                KeepMostSevere(evaluator._readings), "linux.sensors", now, collectorVersion, config, history)),
            .. evaluator._unconfiguredAlarms,
        ];
    }

    private void Evaluate(SensorChipInput chip)
    {
        var isCpu = chip.Name is Intel or Amd;
        if (chip.Name is not { } name || chip.Sensors is null)
        {
            if (isCpu)
                AddFailure("cpu", CpuRead);
            else
                AddFailure("sensors", SensorsRead);
            return;
        }

        // Los chips no dan un límite para Tdie ni Tccd, y cada modelo tiene el suyo: se configura por modelo.
        var cpuLimits = isCpu ? _config.ThresholdFor(CpuTemperature, chip.CpuModel) : null;
        if (isCpu)
            _cpuModel ??= chip.CpuModel;
        var sensors = chip.Sensors.Select(s => s with { Label = s.Label?.Trim() }).ToList();
        var labels = sensors.CountBy(s => (s.Kind, s.Label)).ToDictionary();
        foreach (var sensor in sensors)
        {
            var channel = Prefix(sensor.Kind) + sensor.Channel;
            var label = string.IsNullOrEmpty(sensor.Label) ? channel
                : labels[(sensor.Kind, sensor.Label)] > 1 ? $"{sensor.Label} ({channel})"
                : sensor.Label;
            var metric = isCpu && sensor.Kind == SensorKind.Temperature
                ? $"{CpuGroup(name, sensor.Label)}.{label}"
                : $"sensors.{sensor.Kind.ToString().ToLowerInvariant()}.{name}.{label}";
            var component = metric.StartsWith("cpu.", StringComparison.Ordinal) ? "cpu" : "sensors";
            var id = chip.Address is { } address ? $"{Source}:{name}:{address}" : null;
            if (id is null)
            {
                // Por ejemplo, el sensor de cada módulo de RAM (jc42): se numeran para que uno no oculte a otro.
                var count = _withoutAddress[metric] = _withoutAddress.GetValueOrDefault(metric) + 1;
                if (count > 1)
                    metric += $" ({count})";
            }

            var configured = metric.StartsWith($"{CpuTemperature}.", StringComparison.Ordinal) ? cpuLimits : null;
            Evaluate(new(component, id, name, Source, _now, _collectorVersion), metric, sensor, configured);
        }
    }

    private static string Prefix(SensorKind kind) => kind switch
    {
        SensorKind.Temperature => "temp",
        SensorKind.Fan => "fan",
        _ => "in",
    };

    private static string CpuGroup(string chip, string? label) => (chip, label) switch
    {
        (Intel, { } text) when IntelTemperature().IsMatch(text) => CpuTemperature,
        (Amd, { } text) when AmdTemperature().IsMatch(text) => CpuTemperature,
        // Tctl sirve para controlar los ventiladores; no es una temperatura real.
        (Amd, "Tctl") => CpuControl,
        _ => "cpu.unidentified",
    };

    [GeneratedRegex("^((Package|Physical) id|Core) [0-9]+$")]
    private static partial Regex IntelTemperature();

    [GeneratedRegex("^(Tdie|Tccd[0-9]+)$")]
    private static partial Regex AmdTemperature();

    /// <summary>Reúne el resultado de cada límite, alarma y fallo, y se queda con el más grave.</summary>
    /// <param name="configured">Límites de la configuración, que se suman a los del chip.</param>
    private void Evaluate(ReadingContext context, string metric, SensorInput sensor, Threshold? configured)
    {
        var (unit, limitRules) = RulesFor(sensor.Kind);
        var results = new List<Reading>();

        var fault = Read("fault", IsFlag);
        var value = Read("input", v => IsPossible(sensor.Kind, v));
        if (fault == 1 || !sensor.Values.ContainsKey("input"))
        {
            AddUnknown();
            value = null;
        }

        var isWarningUnset = AreAllZero("min", "max");
        var isCriticalUnset = sensor.Kind == SensorKind.Voltage && AreAllZero("lcrit", "crit");
        var limits = new List<decimal>();
        foreach (var (name, limitOperator, severity) in limitRules)
        {
            if (IsUnset(name, severity) || Read(name, v => IsPossibleLimit(sensor.Kind, v)) is not { } limit)
                continue;

            limits.Add(limit);
            if (value is { } measured)
            {
                var threshold = severity == HealthStatus.Warning
                    ? new Threshold(limitOperator, Warning: limit)
                    : new Threshold(limitOperator, Critical: limit);
                results.Add(Reading.Measured(context, metric, measured, unit, threshold, null));
            }
        }

        if (configured is not null && value is { } current)
            results.Add(Reading.Measured(context, metric, current, unit, null, configured));

        if (!limits.SequenceEqual(limits.Order()))
            AddUnknown();

        foreach (var (name, _, severity) in limitRules)
            CheckAlarm($"{name}_alarm", severity, IsUnset(name, severity));
        // La alarma general solo cuenta si queda algún límite configurado o si el chip no tiene límites.
        CheckAlarm(
            "alarm", HealthStatus.Warning,
            limits.Count == 0 && limitRules.Any(r => sensor.Values.ContainsKey(r.Name) && IsUnset(r.Name, r.Severity)));

        if (results.Count > 0)
            _readings.Add(MostSevere(results));
        else if (value is { } informational)
            _readings.Add(Reading.Information(context, metric, informational, unit));
        return;

        void AddUnknown() => results.Add(Reading.Unknown(context, metric, UnknownReason.ReadFailed));

        // Un límite de 0 °C o 0 RPM no está configurado; en un voltaje, solo si su pareja también está en 0.
        bool IsUnset(string name, HealthStatus severity) =>
            (severity == HealthStatus.Warning ? isWarningUnset : isCriticalUnset)
            || (sensor.Kind != SensorKind.Voltage && sensor.Values.TryGetValue(name, out var limit) && limit.Value == 0);

        bool AreAllZero(params string[] names)
        {
            var existing = names.Where(sensor.Values.ContainsKey).ToList();
            return existing.Count > 0 && existing.All(n => sensor.Values[n].Value == 0);
        }

        // Devuelve null si el dato no existe. Si existe pero no es válido, también impide que el sensor salga en OK.
        decimal? Read(string name, Func<decimal, bool> isValid)
        {
            if (!sensor.Values.TryGetValue(name, out var read))
                return null;
            if (read.Value is { } number && isValid(number))
                return number;

            AddUnknown();
            return null;
        }

        void CheckAlarm(string name, HealthStatus severity, bool isUnset)
        {
            var flag = Read(name, IsFlag);
            if (flag == 1 && isUnset)
            {
                _unconfiguredAlarms.Add(Reading.Information(
                    context, $"{metric}.{name}", 1, "alarma con límites sin configurar"));
            }
            else if (flag == 1 && (fault != 1 || severity == HealthStatus.Critical))
            {
                // Con un fallo en el sensor, solo cuentan las alarmas críticas.
                var detail = context.Model == Intel && name == "crit_alarm"
                    ? "puede seguir activa aunque baje la temperatura, porque el controlador de Intel no la borra"
                    : null;
                results.Add(Reading.Reported(context, metric, severity, value, unit, $"alarma del chip ({name})", detail));
            }
            else if (flag == 0 && !isUnset && !isWarningUnset)
            {
                results.Add(Reading.Reported(context, metric, HealthStatus.Ok, value, unit, name));
            }
        }
    }

    /// <summary>Unidad y límites de cada tipo de sensor, en el orden que deben seguir sus valores.</summary>
    private static (string Unit, (string Name, ThresholdOperator Operator, HealthStatus Severity)[] Limits) RulesFor(
        SensorKind kind) => kind switch
    {
        SensorKind.Temperature => ("°C",
        [
            ("max", ThresholdOperator.AtLeast, HealthStatus.Warning),
            ("crit", ThresholdOperator.AtLeast, HealthStatus.Critical),
            ("emergency", ThresholdOperator.AtLeast, HealthStatus.Critical),
        ]),
        SensorKind.Fan => ("RPM",
        [
            ("min", ThresholdOperator.Below, HealthStatus.Warning),
            ("max", ThresholdOperator.Above, HealthStatus.Warning),
        ]),
        SensorKind.Voltage => ("V",
        [
            ("lcrit", ThresholdOperator.AtMost, HealthStatus.Critical),
            ("min", ThresholdOperator.Below, HealthStatus.Warning),
            ("max", ThresholdOperator.Above, HealthStatus.Warning),
            ("crit", ThresholdOperator.AtLeast, HealthStatus.Critical),
        ]),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static bool IsFlag(decimal value) => value is 0 or 1;

    // Los máximos de RPM y voltaje son amplios: solo descartan datos absurdos.
    private static bool IsPossible(SensorKind kind, decimal value) => kind switch
    {
        SensorKind.Temperature => value is >= -40 and <= 150,
        SensorKind.Fan => value is >= 0 and <= 100_000,
        _ => value is >= -1_000 and <= 1_000,
    };

    private static bool IsPossibleLimit(SensorKind kind, decimal value) =>
        IsPossible(kind, value) && (kind != SensorKind.Temperature || value > 0);

    private static Reading MostSevere(IEnumerable<Reading> readings) =>
        readings.MinBy(r => Array.IndexOf(MostSevereFirst, r.Indicator!.Status))!;

    /// <summary>Evita que una lectura oculte la alerta de otra con la misma clave.</summary>
    private static List<Reading> KeepMostSevere(IReadOnlyList<Reading> readings)
    {
        var kept = readings
            .Where(r => r.Indicator is not null)
            .GroupBy(r => r.Key)
            .Select(MostSevere)
            .ToHashSet<Reading>(ReferenceEqualityComparer.Instance);
        return [.. readings.Where(r => r.Indicator is null || kept.Contains(r))];
    }

    /// <summary>Los datos sin límites ni alarmas no bastan para que un componente salga en OK.</summary>
    private List<Reading> AddSummaries(List<Reading> readings)
    {
        bool IsCpuTemperature(Reading r) => r.Metric.StartsWith($"{CpuTemperature}.", StringComparison.Ordinal);

        if (!readings.Any(r => IsCpuTemperature(r) && r.Indicator is not null))
        {
            // Si se reconoce la CPU, el chip no ofrece este dato. Si no, puede que falte su controlador.
            var isRecognized = readings.Any(r => r.Value is not null
                && (IsCpuTemperature(r) || r.Metric.StartsWith($"{CpuControl}.", StringComparison.Ordinal)));
            var detail = _cpuModel is { } model
                ? $"no hay límites para «{model}»; se pueden añadir en modelThresholds con la métrica {CpuTemperature}"
                : "no se pudo leer el modelo de la CPU para buscar sus límites";
            readings.Add(Unknown(
                "cpu", CpuRead, isRecognized ? UnknownReason.NotSupported : UnknownReason.ReadFailed,
                isRecognized ? detail : null));
        }

        if (!readings.Any(r => r.Context.Component == "sensors" && r.Indicator is not null))
            readings.Add(Unknown("sensors", SensorsRead, UnknownReason.NotSupported));
        return readings;
    }

    private void AddFailure(string component, string metric) =>
        _readings.Add(Unknown(component, metric, UnknownReason.ReadFailed));

    private Reading Unknown(string component, string metric, UnknownReason reason, string? detail = null) =>
        Reading.Unknown(new(component, null, null, Source, _now, _collectorVersion), metric, reason, detail);
}
