namespace Atalaya.Core;

public enum MemoryTestOutcome
{
    Passed,
    Failed,
    Inconclusive,
}

public sealed record MemoryTest(DateTimeOffset Time, MemoryTestOutcome Outcome)
{
    /// <summary>Traduce los eventos de MemoryDiagnostics-Results; devuelve null si no son un resultado.</summary>
    public static MemoryTestOutcome? OutcomeFor(int eventId) => eventId switch
    {
        1101 or 1201 => MemoryTestOutcome.Passed,
        1102 or 1202 => MemoryTestOutcome.Failed,
        1103 or 1104 => MemoryTestOutcome.Inconclusive,
        _ => null,
    };
}

public sealed record MemoryModule(string Slot, decimal Gigabytes);

/// <summary>Datos de la RAM. Null significa que no se pudo leer la fuente, no que esté vacía.</summary>
/// <param name="Baseline">Módulos de referencia, o null en la primera lectura.</param>
/// <param name="HasEcc">Null si no se sabe si hay ECC.</param>
public sealed record MemoryInput(
    IReadOnlyList<MemoryModule>? Modules,
    IReadOnlyList<MemoryModule>? Baseline,
    bool? HasEcc,
    IReadOnlyList<MemoryTest>? Tests,
    IReadOnlyList<DateTimeOffset>? Crashes,
    IReadOnlyList<WheaEvent>? WheaEvents,
    IReadOnlyList<DateTimeOffset>? FirmwareLimits = null);

/// <summary>Reglas de RAM para las fuentes de Windows.</summary>
public sealed class MemoryEvaluator
{
    internal static readonly string[] RequiredMetrics =
    [
        "memory.missing_modules", "memory.missing_gb", "memory.test.failed", "memory.crashes",
        "whea.47.count_1h",
    ];

    private const string WindowsTestSource = "MemoryDiagnostics-Results";

    internal const string TestAdvice = "se recomienda el diagnóstico de memoria de Windows (mdsched.exe), que reinicia el equipo";

    private readonly DateTimeOffset _now;
    private readonly string _collectorVersion;
    private readonly AtalayaConfig _config;
    private readonly List<Reading> _readings = [];
    private readonly string _testSource;

    private MemoryEvaluator(
        DateTimeOffset now, string collectorVersion, AtalayaConfig config, string testSource = WindowsTestSource)
    {
        _testSource = testSource;
        _now = now;
        _collectorVersion = collectorVersion;
        _config = config;
    }

    public static IReadOnlyList<Reading> Evaluate(
        MemoryInput input, DateTimeOffset now, string collectorVersion, AtalayaConfig config)
    {
        var evaluator = new MemoryEvaluator(now, collectorVersion, config);
        evaluator.EvaluateModules(input.Modules, input.Baseline);
        evaluator.EvaluateTests(input.Tests);
        evaluator.EvaluateCrashes(input.Crashes, input.Tests);
        evaluator.EvaluateWhea(input.WheaEvents, input.HasEcc);
        return evaluator._readings;
    }

    /// <summary>Evalúa solo los módulos y las pruebas de memoria, por ejemplo en Linux.</summary>
    internal static IReadOnlyList<Reading> EvaluateModulesAndTests(
        MemoryInput input, DateTimeOffset now, string collectorVersion, AtalayaConfig config, string testSource)
    {
        var evaluator = new MemoryEvaluator(now, collectorVersion, config, testSource);
        evaluator.EvaluateModules(input.Modules, input.Baseline);
        evaluator.EvaluateTests(input.Tests);
        return evaluator._readings;
    }

    private void EvaluateModules(IReadOnlyList<MemoryModule>? modules, IReadOnlyList<MemoryModule>? baseline)
    {
        const string source = "SMBIOS";
        if (modules is not { Count: > 0 })
        {
            AddUnknown(source, "memory.missing_modules");
            AddUnknown(source, "memory.missing_gb");
            return;
        }

        foreach (var module in modules)
            _readings.Add(Reading.Information(
                Context(source), $"memory.module.{module.Slot}.gb", module.Gigabytes, "GB"));

        var reference = baseline ?? modules;
        var missingGigabytes = reference.Sum(m => m.Gigabytes) - modules.Sum(m => m.Gigabytes);
        AddMeasured(source, "memory.missing_modules", Math.Max(0, reference.Count - modules.Count), "módulos");
        AddMeasured(source, "memory.missing_gb", Math.Max(0, missingGigabytes), "GB");
    }

    private void EvaluateTests(IReadOnlyList<MemoryTest>? tests)
    {
        var source = _testSource;
        const string metric = "memory.test.failed";
        if (tests is null)
        {
            AddUnknown(source, metric);
            return;
        }

        // Una prueba limpia con fecha futura no es fiable y no puede ocultar un fallo.
        var latest = tests
            .Where(t => t.Outcome == MemoryTestOutcome.Failed || IsCleanTest(t))
            .MaxBy(t => t.Time);

        if (latest is not null)
        {
            _readings.Add(Reading.Information(
                Context(source), "memory.test.age_days",
                Math.Max(0, (decimal)Math.Floor((_now - latest.Time).TotalDays)), "días"));
        }

        if (latest is null)
            AddUnknown(source, metric, UnknownReason.MemoryTestMissing);
        else if (latest.Outcome == MemoryTestOutcome.Failed)
            AddMeasured(source, metric, 1, null, "el último diagnóstico con resultado encontró errores");
        else if (latest.Time < _now.AddDays(-_config.MemoryTestValidDays))
            AddUnknown(source, metric, UnknownReason.MemoryTestExpired);
        else
            AddMeasured(source, metric, 0);
    }

    private void EvaluateCrashes(IReadOnlyList<DateTimeOffset>? crashes, IReadOnlyList<MemoryTest>? tests)
    {
        const string source = "WER-SystemErrorReporting";
        const string metric = "memory.crashes";
        if (crashes is null)
        {
            AddUnknown(source, metric);
            return;
        }

        var from = _now.AddDays(-_config.CrashWindowDays);
        var recent = crashes.Where(c => c >= from).ToList();
        // Solo una prueba limpia posterior al último pantallazo descarta los anteriores.
        var cleared = recent.Count > 0 && tests?.Any(t => IsCleanTest(t) && t.Time > recent.Max()) == true;
        AddMeasured(
            source, metric, cleared ? 0 : recent.Count, "pantallazos",
            $"no demuestran que falle la RAM; {TestAdvice}");
    }

    private void EvaluateWhea(IReadOnlyList<WheaEvent>? events, bool? hasEcc)
    {
        const string source = "WHEA-Logger";
        const string corrected = "whea.47.count_1h";
        if (events is null)
        {
            AddUnknown(source, corrected);
            return;
        }

        var from = _now.AddDays(-_config.AlertWindowDays);
        var correctedEvents = events.Where(e => e.Id == 47).ToList();
        if (correctedEvents.Count > 0 || hasEcc == true)
            AddMeasured(source, corrected, WheaEvents.MaxInOneHour(correctedEvents, from), "eventos", TestAdvice);
        else
            AddUnknown(source, corrected, hasEcc is null ? UnknownReason.ReadFailed : UnknownReason.NotSupported);
    }

    private bool IsCleanTest(MemoryTest test) => test.Outcome == MemoryTestOutcome.Passed && test.Time <= _now;

    private ReadingContext Context(string source) => new("memory", "memory", null, source, _now, _collectorVersion);

    private void AddMeasured(string source, string metric, decimal value, string? unit = null, string? detail = null) =>
        _readings.Add(Reading.Measured(
            Context(source), metric, value, unit, null, _config.ThresholdFor(metric), detail));

    private void AddUnknown(string source, string metric, UnknownReason reason = UnknownReason.ReadFailed) =>
        _readings.Add(Reading.Unknown(Context(source), metric, reason));
}
