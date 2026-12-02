namespace Atalaya.Core;

/// <param name="Name">Carpeta del módulo en EDAC, por ejemplo «dimm3» o «rank0».</param>
/// <param name="Label">Etiqueta del módulo, o null si no se pudo leer.</param>
/// <param name="Location">Posición lógica, por ejemplo «channel 0 slot 1», o null si no se pudo leer.</param>
public sealed record EdacDimmInput(
    string Name, string? Label, string? Location, SourceValue Corrected, SourceValue Uncorrected);

/// <param name="Dimms">Null si no se pudieron leer.</param>
public sealed record EdacControllerInput(
    int Index,
    SourceValue SecondsSinceReset,
    SourceValue Corrected,
    SourceValue Uncorrected,
    SourceValue CorrectedNoInfo,
    SourceValue UncorrectedNoInfo,
    IReadOnlyList<EdacDimmInput>? Dimms);

/// <param name="BootId">Identifica el arranque, o null si no se pudo leer.</param>
/// <param name="Controllers">Null si no se pudieron leer; vacío si Linux no ofrece EDAC.</param>
public sealed record EdacInput(string? BootId, IReadOnlyList<EdacControllerInput>? Controllers);

/// <param name="Modules">Null si no se pudieron leer.</param>
/// <param name="HasEcc">Null si no se sabe si hay ECC.</param>
public sealed record SmbiosMemoryInput(IReadOnlyList<MemoryModule>? Modules, bool? HasEcc);

/// <summary>Reglas de RAM en Linux: módulos y ECC de SMBIOS, errores de EDAC y pruebas registradas a mano.</summary>
// shortcut: identifica los módulos por su posición en EDAC, que no da el número de serie; si se cambia un módulo, su
// alerta puede seguir hasta que pase alertWindowDays. Añadir un comando para aceptarlo si ocurre a menudo.
public static class LinuxMemoryEvaluator
{
    internal const string TestAdvice =
        "se recomienda una prueba con Memtest86+ o MemTest86, que se inicia fuera de Linux";

    private const string Source = "EDAC";
    private const string StateSetting = "linux.edac";
    private const string KnownSetting = "linux.edac.known";
    private const string UncorrectedMetric = "memory.ue";
    private const string CorrectedMetric = "memory.ce_24h";

    /// <param name="Seconds">Segundos desde que se reiniciaron los contadores de cada controlador.</param>
    private sealed record State(
        string BootId, Dictionary<string, decimal> Counters, Dictionary<string, decimal> Seconds);

    /// <param name="edac">Null si falló el lector.</param>
    /// <param name="smbios">Null si falló el lector.</param>
    public static IReadOnlyList<Reading> Evaluate(
        EdacInput? edac,
        SmbiosMemoryInput? smbios,
        DateTimeOffset now,
        string collectorVersion,
        AtalayaConfig config,
        HistoryStore history)
    {
        var memory = EventHistory.Merge(new MemoryInput(smbios?.Modules, null, smbios?.HasEcc, [], [], []), history);
        var readings = MemoryEvaluator.EvaluateModulesAndTests(
            memory, now, collectorVersion, config, ManualMemoryTest.Source).ToList();
        if (smbios?.HasEcc == false)
        {
            readings.Add(Reading.Unknown(
                new("memory", null, null, "SMBIOS", now, collectorVersion), "memory.ecc_errors",
                UnknownReason.NotSupported));
        }

        var counters = new List<Reading>();
        if (edac?.Controllers is { Count: > 0 } controllers)
            counters.AddRange(EvaluateControllers(edac.BootId, controllers, now, collectorVersion, config, history));
        else if (smbios?.HasEcc != false)
            // Con ECC, o sin saber si lo hay, puede faltar el controlador de EDAC.
            counters.Add(Reading.Unknown(Context(null), "memory.edac.read", UnknownReason.ReadFailed));

        return [.. readings, .. KnownReadings.Compare(counters, KnownSetting, now, collectorVersion, config, history)];

        ReadingContext Context(string? id) => new("memory", id, null, Source, now, collectorVersion);
    }

    private static List<Reading> EvaluateControllers(
        string? bootId,
        IReadOnlyList<EdacControllerInput> controllers,
        DateTimeOffset now,
        string collectorVersion,
        AtalayaConfig config,
        HistoryStore history)
    {
        var saved = history.ReadSetting(StateSetting) ?? "";
        // Los contadores empiezan en 0 al cargar el controlador, así que en otro arranque todo es nuevo.
        var previous = StrictJson.Parse<State>(saved) is { } state && bootId is not null && state.BootId == bootId
            ? state
            : new State("", [], []);
        var next = new State(bootId ?? "", [], []);
        var labels = controllers.SelectMany(c => c.Dimms ?? []).Select(d => PhysicalLabel(d)).OfType<string>()
            .CountBy(label => label).ToDictionary();
        var readings = new List<Reading>();

        foreach (var controller in controllers)
        {
            var mc = $"mc{controller.Index}";
            var isReset = false;
            if (controller.SecondsSinceReset.Value is { } seconds)
            {
                next.Seconds[mc] = seconds;
                isReset = previous.Seconds.TryGetValue(mc, out var before) && seconds < before;
            }

            decimal? Count(string key, SourceValue value)
            {
                if (value.Value is not { } count || count < 0)
                    return null;

                next.Counters[key] = count;
                // Si el contador bajó o se reinició, todo su valor es nuevo.
                return !isReset && previous.Counters.TryGetValue(key, out var before) && count >= before
                    ? count - before
                    : count;
            }

            decimal uncorrected = 0, corrected = 0;
            foreach (var dimm in controller.Dimms ?? [])
            {
                var label = PhysicalLabel(dimm) is { } physical
                    ? labels[physical] > 1 ? $"{physical} ({dimm.Name})" : physical
                    : $"{mc} {(dimm.Location?.Trim() is { Length: > 0 } location ? location : dimm.Name)} "
                      + "(ubicación física desconocida)";
                var ue = Count($"{mc}/{dimm.Name}/ue", dimm.Uncorrected);
                var ce = Count($"{mc}/{dimm.Name}/ce", dimm.Corrected);
                uncorrected += ue ?? 0;
                corrected += ce ?? 0;
                Add($"edac:{mc}:{dimm.Name}", label, ue, ce);
            }

            if (controller.Dimms is null)
            {
                readings.Add(Reading.Unknown(
                    new("memory", $"edac:{mc}", null, Source, now, collectorVersion), "memory.edac.read",
                    UnknownReason.ReadFailed));
            }

            // Los errores que el total no explica con los módulos tampoco tienen ubicación.
            Add(
                $"edac:{mc}", $"{mc} sin ubicación",
                Unlocated(Count($"{mc}/ue_noinfo", controller.UncorrectedNoInfo), Count($"{mc}/ue", controller.Uncorrected), uncorrected),
                Unlocated(Count($"{mc}/ce_noinfo", controller.CorrectedNoInfo), Count($"{mc}/ce", controller.Corrected), corrected));
        }

        var json = StrictJson.Serialize(next);
        if (json != saved)
            history.SaveSetting(StateSetting, json);
        return readings;

        void Add(string id, string label, decimal? ue, decimal? ce)
        {
            var context = new ReadingContext("memory", id, null, Source, now, collectorVersion);
            var from = now.AddDays(-config.AlertWindowDays);
            readings.Add(Measure(
                context, $"{UncorrectedMetric}.{label}", UncorrectedMetric, Save("memory.ue.new", ue)
                    .Where(s => s.Time >= from).Sum(s => s.Value), ue is null));
            readings.Add(Measure(
                context, $"{CorrectedMetric}.{label}", CorrectedMetric,
                MaxInOneDay(Save("memory.ce.new", ce).Where(s => s.Time >= from)), ce is null));

            IReadOnlyList<CounterSample> Save(string metric, decimal? errors)
            {
                if (errors > 0)
                    history.Add(id, metric, new CounterSample(now, errors.Value));
                return history.Read(id, metric);
            }
        }

        Reading Measure(ReadingContext context, string metric, string thresholdMetric, decimal errors, bool failed)
        {
            var reading = Reading.Measured(
                context, metric, errors, "errores", null, config.ThresholdFor(thresholdMetric), TestAdvice);
            // Un fallo impide el OK, pero no oculta los errores ya guardados.
            return failed && reading.Indicator!.Status == HealthStatus.Ok
                ? Reading.Unknown(context, metric, UnknownReason.ReadFailed)
                : reading;
        }
    }

    /// <summary>Devuelve la etiqueta física, o null si es la que pone Linux o un controlador (contienen «#»).</summary>
    private static string? PhysicalLabel(EdacDimmInput dimm) =>
        dimm.Label?.Trim() is { Length: > 0 } label && !label.Contains('#') ? label : null;

    private static decimal? Unlocated(decimal? noInfo, decimal? total, decimal located) =>
        noInfo is null && total is null ? null : Math.Max(noInfo ?? 0, (total ?? 0) - located);

    private static decimal MaxInOneDay(IEnumerable<CounterSample> samples)
    {
        var ordered = samples.OrderBy(s => s.Time).ToList();
        decimal max = 0, sum = 0;
        var first = 0;
        for (var last = 0; last < ordered.Count; last++)
        {
            sum += ordered[last].Value;
            while (ordered[last].Time - ordered[first].Time > TimeSpan.FromDays(1))
                sum -= ordered[first++].Value;
            max = Math.Max(max, sum);
        }

        return max;
    }
}
