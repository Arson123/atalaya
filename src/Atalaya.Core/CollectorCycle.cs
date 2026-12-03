namespace Atalaya.Core;

public static class PluginNames
{
    public const string Machine = "machine";
    public const string Memory = "memory";
    public const string Network = "network";
    public const string Battery = "battery";
    public const string Gpu = "gpu";
    public const string Disks = "disks";
    public const string Raid = "raid";
    public const string Sensors = "sensors";
    public const string Throttling = "throttling";
    public const string Edac = "edac";
    public const string Smbios = "smbios";
    public const string Rasdaemon = "rasdaemon";
}

/// <param name="Nvidia">Null si falló la lectura.</param>
public sealed record GpuPluginResult(IReadOnlyList<GpuInput>? Nvidia, int Others);

/// <summary>Coordina los lectores, las reglas, el historial y las alertas. No admite llamadas simultáneas.</summary>
/// <param name="rules">Lectores y reglas del sistema operativo.</param>
/// <param name="runPlugin">Ejecuta un lector aislado y devuelve su salida, o null si falla.</param>
/// <param name="bmcReportPath">Informe del servicio del BMC, si el sistema lo tiene.</param>
/// <param name="metricsPath">Archivo para Prometheus; solo se escribe si exportMetrics está activo.</param>
public sealed class CollectorCycle(
    AtalayaConfig config,
    HistoryStore history,
    string smartReportPath,
    string logDirectory,
    string collectorVersion,
    ISystemRules rules,
    Func<string, CancellationToken, Task<string?>> runPlugin,
    string? bmcReportPath = null,
    string? metricsPath = null)
{
    private const string LastReportSetting = "smart.last_report";
    private const string DiskReadMetric = "disk.read";
    private const string SubscriptionMetric = "events.subscription";
    private const string MachineMetric = "machine.type";

    private static readonly Indicator Recovered = new(HealthStatus.Ok);

    private readonly PluginReader _plugins = new(runPlugin);
    private readonly DiskTracker _disks = new(config, history, collectorVersion, rules.ReportsDiskHealth, rules.SystemName);
    private readonly Dictionary<(string Id, string Metric), Indicator> _logged = [];
    private IReadOnlyList<Reading> _diskReadings = [];
    private DateTimeOffset? _diskReportTime;
    private DateOnly? _lastCleanup;

    /// <param name="isSubscribed">Indica si funciona la suscripción a los eventos de Windows.</param>
    public async Task<MachineSnapshot> RunAsync(
        DateTimeOffset now, bool isSubscribed, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Los lectores son independientes; solo las reglas y el historial se procesan en orden.
        var machineTask = _plugins.ReadAsync<bool?>(PluginNames.Machine, cancellationToken);
        var systemTask = rules.ReadAsync(_plugins, cancellationToken);
        var networkTask = _plugins.ReadAsync<List<NetworkAdapterInput>>(PluginNames.Network, cancellationToken);
        var batteryTask = _plugins.ReadAsync<List<BatteryInput>>(PluginNames.Battery, cancellationToken);
        var gpuTask = _plugins.ReadAsync<GpuPluginResult>(PluginNames.Gpu, cancellationToken);
        await Task.WhenAll(machineTask, systemTask, networkTask, batteryTask, gpuTask);

        var system = (await systemTask)(now);
        var gpu = (await gpuTask)?.Value;

        var readings = new List<Reading>();
        readings.AddRange(system.MemoryAndCpu);
        readings.AddRange(NetworkEvaluator.Evaluate(
            (await networkTask)?.Value, now, collectorVersion, config, history, rules.NetworkSource));
        readings.AddRange(BatteryEvaluator.Evaluate(
            (await batteryTask)?.Value, now, collectorVersion, config, rules.BatterySource));
        readings.AddRange(GpuEvaluator.Evaluate(
            gpu?.Nvidia, gpu?.Others ?? 0, now, collectorVersion, config, history));
        readings.AddRange(system.Sensors);
        if (!isSubscribed)
        {
            readings.Add(Reading.Unknown(
                new ReadingContext("cpu", "cpu", null, "suscripción a eventos", now, collectorVersion),
                SubscriptionMetric, UnknownReason.ReadFailed));
        }

        var (diskTime, isNewDiskData) = await UpdateDisksAsync(now, cancellationToken);
        readings.AddRange(_diskReadings);
        readings.AddRange(Redfish.RedfishEvaluator.Evaluate(ReadBmcReport(now), now, collectorVersion, config, history));

        var isVirtualMachine = (await machineTask)?.Value;
        var complete = MachineSnapshot.Complete(readings, isVirtualMachine, now, collectorVersion);
        ProcessAlerts(complete, diskTime, isNewDiskData);
        LogChanges(complete);
        CleanUp(now);
        var snapshot = MachineSnapshot.Create(complete, isVirtualMachine, now, collectorVersion, history.ReadAlerts());
        WriteMetrics(snapshot);
        return snapshot;
    }

    /// <summary>
    /// Evalúa cada informe SMART con su fecha original. Devuelve esa fecha y si los datos son nuevos: repetir un
    /// informe no cuenta como otra lectura ni puede cerrar una alerta.
    /// </summary>
    private async Task<(DateTimeOffset Time, bool IsNew)> UpdateDisksAsync(
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Admite que se pierda un informe y un pequeño retraso.
        var maxAge = TimeSpan.FromSeconds(2 * config.SmartIntervalSeconds) + TimeSpan.FromMinutes(5);
        if (SmartReport.Read(smartReportPath, now, maxAge) is not { } report)
        {
            _diskReportTime = null;
            _diskReadings = _disks.Evaluate(null, null, now);
            return (now, true);
        }

        if (_diskReportTime == report.Time)
            return (report.Time, false);

        // Windows solo consulta los discos cuando hay un informe nuevo, para reducir el riesgo de despertarlos.
        var windowsTask = _plugins.ReadAsync<List<WindowsDiskInput>>(PluginNames.Disks, cancellationToken);
        var raidTask = _plugins.ReadAsync<List<RaidVolumeInput>>(PluginNames.Raid, cancellationToken);
        await Task.WhenAll(windowsTask, raidTask);
        var windows = (await windowsTask)?.Value;
        var volumes = (await raidTask)?.Value;
        _diskReadings = RaidEvaluator.Evaluate(
            volumes, _disks.Evaluate(report.Results, windows, report.Time), report.Time, collectorVersion,
            rules.RaidSource);
        // Si falla alguna de las dos consultas, se repite en el siguiente ciclo.
        _diskReportTime = windows is null || volumes is null ? null : report.Time;

        var ticks = report.Time.UtcTicks;
        // Una fecha guardada posterior a la actual viene de un reloj adelantado: no debe bloquear los informes nuevos.
        var isNew = !long.TryParse(history.ReadSetting(LastReportSetting), out var last)
            || ticks > last
            || (last > now.UtcTicks && ticks != last);
        if (isNew)
        {
            history.SaveSetting(LastReportSetting, ticks.ToString());
            if (report.Usage is { } usage)
                history.SaveUsage(UsageServices.SmartReader, usage);
        }

        return (report.Time, isNew);
    }

    private void WriteMetrics(MachineSnapshot snapshot)
    {
        if (!config.ExportMetrics || metricsPath is null)
            return;

        try
        {
            ReportFile.Write(metricsPath, PrometheusText.Format(snapshot));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // La vigilancia sigue; Prometheus lo verá como datos antiguos (AtalayaSinDatos).
            Console.Error.WriteLine($"No se pudo escribir el archivo de métricas: {e.Message}");
        }
    }

    /// <summary>Admite que se pierda un informe y un pequeño retraso, como con el informe SMART.</summary>
    private Redfish.BmcReport? ReadBmcReport(DateTimeOffset now) =>
        bmcReportPath is not null && config.Bmc is { } bmc
            ? Redfish.BmcReport.Read(bmcReportPath, now, TimeSpan.FromSeconds(2 * bmc.IntervalSeconds + 60))
            : null;

    private void ProcessAlerts(IReadOnlyList<Reading> readings, DateTimeOffset diskTime, bool isNewDiskData)
    {
        var current = new HashSet<(string Id, string Metric)>();
        foreach (var reading in readings)
        {
            if (reading.Indicator is not { } indicator)
                continue;

            var key = reading.Key;
            // Si hay varias lecturas con la misma clave, no deben contar como varios ciclos.
            if (!current.Add(key))
                continue;

            // Las lecturas repetidas y las conservadas de un disco en reposo no cuentan como nuevas.
            // Los discos que lee el BMC tienen su propio informe y no dependen del informe SMART.
            var isDisk = reading.Context.Component == "disk" && reading.Context.DataSource != "Redfish";
            if (isDisk && (!isNewDiskData || reading.Context.Timestamp < diskTime))
                continue;

            UpdateAlert(key, history.ReadAlertState(key.Id, key.Metric), indicator, reading);
        }

        // Algunas métricas solo existen mientras falla la fuente. Si ya no aparecen, cuentan como recuperadas.
        foreach (var (id, metric, state) in history.ReadAlertStates())
        {
            if (IsSourceFailure(metric)
                && !current.Contains((id, metric))
                && state != AlertState.Initial
                && (metric != DiskReadMetric || isNewDiskData))
            {
                UpdateAlert((id, metric), state, Recovered, null);
            }
        }
    }

    private void UpdateAlert((string Id, string Metric) key, AlertState state, Indicator indicator, Reading? reading)
    {
        var (next, severity) = AlertRules.Next(state, indicator, config.UnknownAlertCycles, config.RecoveryCycles);
        if (next == state)
            return;

        var alert = severity is { } value && reading is not null && !IsAlreadyAlertedByOtherSource(reading, value)
            ? new SnapshotAlert(
                0, reading.Context.Timestamp, reading.Context.Component, reading.Context.StableId, reading.Metric,
                value, reading.Explanation ?? reading.Metric)
            : null;
        history.SaveAlertState(key.Id, key.Metric, next, alert);
    }

    /// <summary>
    /// RF-SRV-04: un disco que ya avisó por SMART no vuelve a avisar por el BMC, ni al revés, salvo que sea más grave.
    /// Sus lecturas se siguen viendo. Los Unknown y los problemas de la misma fuente avisan como siempre.
    /// </summary>
    private bool IsAlreadyAlertedByOtherSource(Reading reading, HealthStatus severity)
    {
        if (reading.Context.Component != "disk" || reading.Context.StableId is not { } id
            || severity is not (HealthStatus.Warning or HealthStatus.Critical))
        {
            return false;
        }

        static bool IsBmc(string metric) => metric.StartsWith("bmc.", StringComparison.Ordinal);
        return history.ReadAlertStates().Any(other =>
            other.Id == id
            && IsBmc(other.Metric) != IsBmc(reading.Metric)
            && other.State.Active is HealthStatus.Warning or HealthStatus.Critical
            && (int)other.State.Active >= (int)severity);
    }

    private static bool IsSourceFailure(string metric) =>
        metric is SubscriptionMetric or MachineMetric || metric.EndsWith(".read", StringComparison.Ordinal);

    /// <summary>Solo registra los cambios de estado: guardar cada ciclo ocuparía demasiado espacio.</summary>
    private void LogChanges(IReadOnlyList<Reading> readings)
    {
        foreach (var reading in readings)
        {
            if (reading.Indicator is not { } indicator)
                continue;

            var key = reading.Key;
            if (_logged.TryGetValue(key, out var previous) && previous == indicator)
                continue;

            JsonLog.Append(logDirectory, reading);
            _logged[key] = indicator;
        }
    }

    private void CleanUp(DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        if (_lastCleanup == today)
            return;

        var cutoff = now.AddDays(-config.HistoryDays);
        history.DeleteBefore(cutoff);
        if (Directory.Exists(logDirectory))
            JsonLog.DeleteBefore(logDirectory, cutoff);
        _lastCleanup = today;
    }
}
