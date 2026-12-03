namespace Atalaya.Core.Redfish;

/// <summary>
/// Reglas del BMC (RF-SRV-01 y 02): el estado que da cada recurso, en su componente. Un dato que falta nunca sale OK.
/// </summary>
public static class RedfishEvaluator
{
    private const string Source = "Redfish";
    private const string LogMetric = "bmc.log.critical_count";

    // Un evento antiguo no indica un fallo actual: solo pide revisar el registro (propuesta aprobada).
    private static readonly Threshold DefaultLogThreshold = new(ThresholdOperator.AtLeast, Warning: 1);

    // El reloj del BMC puede estar desajustado: las fechas muy futuras no son fiables.
    private static readonly TimeSpan FutureTolerance = TimeSpan.FromDays(1);

    /// <param name="report">Null si falta, es antiguo o no es válido.</param>
    public static IReadOnlyList<Reading> Evaluate(
        BmcReport? report, DateTimeOffset now, string collectorVersion, AtalayaConfig config, HistoryStore history)
    {
        // Sin BMC configurado, el equipo no es un servidor vigilado por Redfish.
        if (config.Bmc is null)
            return [];

        var readings = new List<Reading>();
        if (report?.Resources is { } resources && report.Log is { } log)
        {
            foreach (var resource in resources.Where(r => r.State != "Absent"))
                readings.AddRange(EvaluateResource(resource, report.Time, collectorVersion));
            readings.AddRange(EvaluateLog(log, report.LogTruncated, report.Time, collectorVersion, config));
        }

        var problem = report is null ? "no hay un informe reciente del servicio del BMC"
            : report.Error is { } error ? error
            : report.Complete ? null
            : "recorrido incompleto: algún recurso no respondió o se alcanzó un límite";
        if (problem is not null)
        {
            readings.Add(Reading.Unknown(
                Context("power", "bmc", null, now, collectorVersion), "bmc.read", UnknownReason.ReadFailed, problem));
        }

        // Los recursos que dejan de aparecer, o todos si no se pudo leer el BMC, pasan a Unknown.
        return KnownReadings.Compare(readings, "redfish", now, collectorVersion, config, history);
    }

    private static IEnumerable<Reading> EvaluateResource(RedfishResource resource, DateTimeOffset time, string version)
    {
        var context = Context(Component(resource.Kind), resource.StableId, resource.Model, time, version) with
        {
            Firmware = resource.Firmware,
        };
        var metric = $"bmc.{resource.Kind.ToString().ToLowerInvariant()}.{resource.Name}";
        var status = Status(resource.Health);

        if (status is null)
            yield return Reading.Unknown(context, metric, UnknownReason.ReadFailed, "el BMC no da un estado válido");
        else if (resource.State is not (null or "Enabled") && status == HealthStatus.Ok)
            // Apagado, de reserva o en pruebas: se muestra, pero no demuestra que funcione.
            yield return Reading.Information(context, metric, 0, $"estado {resource.State}");
        else
            yield return Reading.Reported(context, metric, status.Value, null, null, $"Health = {resource.Health}");

        if (resource.Kind is RedfishKind.System or RedfishKind.Chassis && Status(resource.HealthRollup) is { } rollup)
        {
            yield return Reading.Reported(
                context, $"{metric}.rollup", rollup, null, null, $"HealthRollup = {resource.HealthRollup}");
        }
    }

    private static IEnumerable<Reading> EvaluateLog(
        IReadOnlyList<RedfishLogEntry> log, bool truncated, DateTimeOffset time, string version, AtalayaConfig config)
    {
        var context = Context("power", "bmc-log", null, time, version);
        var from = time.AddDays(-config.AlertWindowDays);
        var future = log.Count(e => e.Created > time + FutureTolerance);
        var critical = log.Count(e => e.Severity == "Critical" && e.Created >= from && e.Created <= time + FutureTolerance);

        yield return Reading.Measured(
            context, LogMetric, critical, "eventos", null, config.ThresholdFor(LogMetric) ?? DefaultLogThreshold,
            "revisa el registro de eventos del BMC: un evento antiguo no indica un fallo actual");
        if (future > 0)
            yield return Reading.Information(context, "bmc.log.future_entries", future, "eventos");
        if (truncated)
            yield return Reading.Information(context, "bmc.log.reviewed_entries", log.Count, "eventos");
    }

    private static HealthStatus? Status(string? health) => health switch
    {
        "OK" => HealthStatus.Ok,
        "Warning" => HealthStatus.Warning,
        "Critical" => HealthStatus.Critical,
        _ => null,
    };

    private static string Component(RedfishKind kind) => kind switch
    {
        RedfishKind.Processor => "cpu",
        RedfishKind.Memory => "memory",
        RedfishKind.Drive => "disk",
        RedfishKind.Fan or RedfishKind.Sensor => "sensors",
        _ => "power",
    };

    private static ReadingContext Context(
        string component, string id, string? model, DateTimeOffset time, string version) =>
        new(component, id, model, Source, time, version);
}
