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
public sealed record SensorChipInput(string? Name, string? Address, IReadOnlyList<SensorInput>? Sensors);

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
    private const string CpuTemperature = "cpu.temperature";
    private const string CpuControl = "cpu.control";
    private const string CpuRead = $"{CpuTemperature}.read";
    private const string SensorsRead = "sensors.read";
    private const string KnownSetting = "linux.sensors";

    // Los discos y las GPU tienen sus propios lectores.
    private static readonly string[] ExcludedChips = ["nvme", "drivetemp", "amdgpu", "radeon", "nouveau"];

    private static readonly HealthStatus[] MostSevereFirst =
        [HealthStatus.Critical, HealthStatus.Warning, HealthStatus.Unknown, HealthStatus.Ok];

    private readonly DateTimeOffset _now;
    private readonly string _collectorVersion;
    private readonly TimeSpan _maxAge;
    private readonly List<Reading> _readings = [];
    private readonly List<Reading> _unconfiguredAlarms = [];

    private LinuxSensorEvaluator(DateTimeOffset now, string collectorVersion, AtalayaConfig config)
    {
        _now = now;
        _collectorVersion = collectorVersion;
        _maxAge = TimeSpan.FromDays(config.HistoryDays);
    }

    /// <param name="Seen">Última vez que apareció el sensor.</param>
    /// <param name="Evaluated">Última vez que tuvo un estado válido, o null si nunca lo tuvo.</param>
    private sealed record KnownSensor(
        string Component,
        string StableId,
        string? Model,
        string Metric,
        DateTimeOffset Seen,
        DateTimeOffset? Evaluated);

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
            .. evaluator.AddSummaries(evaluator.CompareWithKnown(KeepMostSevere(evaluator._readings), history)),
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
            Evaluate(new(component, id, name, Source, _now, _collectorVersion), metric, sensor);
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
    private void Evaluate(ReadingContext context, string metric, SensorInput sensor)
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
            var isUnset = severity == HealthStatus.Warning ? isWarningUnset : isCriticalUnset;
            if (isUnset || Read(name, v => IsPossibleLimit(sensor.Kind, v)) is not { } limit)
                continue;
            // En un ventilador, 0 significa que no hay límite.
            if (sensor.Kind == SensorKind.Fan && limit == 0)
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

        if (!limits.SequenceEqual(limits.Order()))
            AddUnknown();

        foreach (var (name, _, severity) in limitRules)
            CheckAlarm($"{name}_alarm", severity, severity == HealthStatus.Warning && isWarningUnset);
        CheckAlarm("alarm", HealthStatus.Warning, isWarningUnset && limits.Count == 0);

        if (results.Count > 0)
            _readings.Add(MostSevere(results));
        else if (value is { } informational)
            _readings.Add(Reading.Information(context, metric, informational, unit));
        return;

        void AddUnknown() => results.Add(Reading.Unknown(context, metric, UnknownReason.ReadFailed));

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
            else if (flag == 0 && !isWarningUnset)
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

    /// <summary>
    /// Pasa a Unknown los sensores que desaparecen o pierden sus límites y alarmas. Deja de esperarlos cuando pasa el
    /// periodo del historial. Solo compara los que tienen una dirección fiable.
    /// </summary>
    private List<Reading> CompareWithKnown(List<Reading> readings, HistoryStore history)
    {
        var saved = history.ReadSetting(KnownSetting) ?? "[]";
        var known = new Dictionary<(string, string), KnownSensor>();
        foreach (var sensor in StrictJson.Parse<List<KnownSensor>>(saved) ?? [])
        {
            if (IsRecent(sensor.Seen))
                known[(sensor.StableId, sensor.Metric)] = sensor;
        }

        var result = new List<Reading>();
        var updated = new List<KnownSensor>();
        foreach (var reading in readings)
        {
            if (reading.Context.StableId is not { } id)
            {
                result.Add(reading);
                continue;
            }

            known.Remove((id, reading.Metric), out var previous);
            var lostLimits = reading.Indicator is null && previous?.Evaluated is { } last && IsRecent(last);
            result.Add(lostLimits
                ? Reading.Unknown(reading.Context, reading.Metric, UnknownReason.ReadFailed)
                : reading);

            var isEvaluated = reading.Indicator is { Status: not HealthStatus.Unknown };
            updated.Add(new(
                reading.Context.Component, id, reading.Context.Model, reading.Metric,
                LinuxRules.RefreshDaily(previous?.Seen, _now),
                isEvaluated ? LinuxRules.RefreshDaily(previous?.Evaluated, _now) : previous?.Evaluated));
        }

        foreach (var sensor in known.Values)
        {
            result.Add(Reading.Unknown(
                new(sensor.Component, sensor.StableId, sensor.Model, Source, _now, _collectorVersion),
                sensor.Metric, UnknownReason.ReadFailed));
            updated.Add(sensor);
        }

        var json = StrictJson.Serialize(updated);
        if (json != saved)
            history.SaveSetting(KnownSetting, json);
        return result;
    }

    private bool IsRecent(DateTimeOffset time) => _now - time <= _maxAge;

    /// <summary>Los datos sin límites ni alarmas no bastan para que un componente salga en OK.</summary>
    private List<Reading> AddSummaries(List<Reading> readings)
    {
        bool IsCpuTemperature(Reading r) => r.Metric.StartsWith($"{CpuTemperature}.", StringComparison.Ordinal);

        if (!readings.Any(r => IsCpuTemperature(r) && r.Indicator is not null))
        {
            // Si se reconoce la CPU, el chip no ofrece este dato. Si no, puede que falte su controlador.
            var isRecognized = readings.Any(r => r.Value is not null
                && (IsCpuTemperature(r) || r.Metric.StartsWith($"{CpuControl}.", StringComparison.Ordinal)));
            readings.Add(Unknown(
                "cpu", CpuRead, isRecognized ? UnknownReason.NotSupported : UnknownReason.ReadFailed));
        }

        if (!readings.Any(r => r.Context.Component == "sensors" && r.Indicator is not null))
            readings.Add(Unknown("sensors", SensorsRead, UnknownReason.NotSupported));
        return readings;
    }

    private void AddFailure(string component, string metric) =>
        _readings.Add(Unknown(component, metric, UnknownReason.ReadFailed));

    private Reading Unknown(string component, string metric, UnknownReason reason) =>
        Reading.Unknown(new(component, null, null, Source, _now, _collectorVersion), metric, reason);
}
