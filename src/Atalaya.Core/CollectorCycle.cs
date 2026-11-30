namespace Atalaya.Core;

public static class PluginNames
{
    public const string Machine = "machine";
    public const string Memory = "memory";
    public const string Network = "network";
    public const string Battery = "battery";
    public const string Gpu = "gpu";
    public const string Disks = "disks";
}

/// <param name="Nvidia">Null si falló la lectura.</param>
public sealed record GpuPluginResult(IReadOnlyList<GpuInput>? Nvidia, int Others);

/// <summary>Coordina los lectores, las reglas, el historial y las alertas. No admite llamadas simultáneas.</summary>
/// <param name="runPlugin">Ejecuta un lector aislado y devuelve su salida, o null si falla.</param>
public sealed class CollectorCycle(
    AtalayaConfig config,
    HistoryStore history,
    string smartReportPath,
    string logDirectory,
    string collectorVersion,
    Func<string, CancellationToken, Task<string?>> runPlugin)
{
    private const string LastReportSetting = "smart.last_report";
    private const string DiskReadMetric = "disk.read";
    private const string SubscriptionMetric = "events.subscription";
    private const string MachineMetric = "machine.type";

    private static readonly Indicator Recovered = new(HealthStatus.Ok);

    private readonly DiskTracker _disks = new(config, history, collectorVersion);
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
        var machineTask = RunAsync<bool?>(PluginNames.Machine, cancellationToken);
        var memoryTask = RunAsync<MemoryInput>(PluginNames.Memory, cancellationToken);
        var networkTask = RunAsync<List<NetworkAdapterInput>>(PluginNames.Network, cancellationToken);
        var batteryTask = RunAsync<List<BatteryInput>>(PluginNames.Battery, cancellationToken);
        var gpuTask = RunAsync<GpuPluginResult>(PluginNames.Gpu, cancellationToken);
        await Task.WhenAll(machineTask, memoryTask, networkTask, batteryTask, gpuTask);

        var memory = EventHistory.Merge(
            (await memoryTask)?.Value ?? new MemoryInput(null, null, null, null, null, null), history);
        var gpu = (await gpuTask)?.Value;

        var readings = new List<Reading>();
        readings.AddRange(MemoryEvaluator.Evaluate(memory, now, collectorVersion, config));
        readings.AddRange(CpuEvaluator.Evaluate(memory.WheaEvents, now, collectorVersion, config));
        readings.AddRange(NetworkEvaluator.Evaluate(
            (await networkTask)?.Value, now, collectorVersion, config, history));
        readings.AddRange(BatteryEvaluator.Evaluate((await batteryTask)?.Value, now, collectorVersion, config));
        readings.AddRange(GpuEvaluator.Evaluate(
            gpu?.Nvidia, gpu?.Others ?? 0, now, collectorVersion, config, history));
        readings.AddRange(SensorEvaluator.Evaluate(now, collectorVersion));
        if (!isSubscribed)
        {
            readings.Add(Reading.Unknown(
                new ReadingContext("cpu", "cpu", null, "suscripción a eventos", now, collectorVersion),
                SubscriptionMetric, UnknownReason.ReadFailed));
        }

        var (diskTime, isNewDiskData) = await UpdateDisksAsync(now, cancellationToken);
        readings.AddRange(_diskReadings);

        var isVirtualMachine = (await machineTask)?.Value;
        var complete = MachineSnapshot.Complete(readings, isVirtualMachine, now, collectorVersion);
        ProcessAlerts(complete, diskTime, isNewDiskData);
        LogChanges(complete);
        CleanUp(now);
        return MachineSnapshot.Create(complete, isVirtualMachine, now, collectorVersion, history.ReadAlerts());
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
        var windows = (await RunAsync<List<WindowsDiskInput>>(PluginNames.Disks, cancellationToken))?.Value;
        _diskReadings = _disks.Evaluate(report.Results, windows, report.Time);
        // Si falla la consulta a Windows, se repite en el siguiente ciclo.
        _diskReportTime = windows is null ? null : report.Time;

        var ticks = report.Time.UtcTicks;
        var isNew = !long.TryParse(history.ReadSetting(LastReportSetting), out var last) || ticks > last;
        if (isNew)
        {
            history.SaveSetting(LastReportSetting, ticks.ToString());
            if (report.Usage is { } usage)
                history.SaveUsage(UsageServices.SmartReader, usage);
        }

        return (report.Time, isNew);
    }

    private async Task<PluginOutput<T>?> RunAsync<T>(string name, CancellationToken cancellationToken)
    {
        try
        {
            return await runPlugin(name, cancellationToken) is { } json ? PluginOutput.Parse<T>(json) : null;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Un fallo en un lector, sea cual sea, no debe detener a los demás; sus datos salen en Unknown.
            return null;
        }
    }

    private void ProcessAlerts(IReadOnlyList<Reading> readings, DateTimeOffset diskTime, bool isNewDiskData)
    {
        var current = new HashSet<(string Id, string Metric)>();
        foreach (var reading in readings)
        {
            if (reading.Indicator is not { } indicator)
                continue;

            var key = Key(reading);
            // Si hay varias lecturas con la misma clave, no deben contar como varios ciclos.
            if (!current.Add(key))
                continue;

            // Las lecturas repetidas y las conservadas de un disco en reposo no cuentan como nuevas.
            var isDisk = reading.Context.Component == "disk";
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

        var alert = severity is { } value && reading is not null
            ? new SnapshotAlert(
                0, reading.Context.Timestamp, reading.Context.Component, reading.Context.StableId, reading.Metric,
                value, reading.Explanation ?? reading.Metric)
            : null;
        history.SaveAlertState(key.Id, key.Metric, next, alert);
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

            var key = Key(reading);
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

    private static (string Id, string Metric) Key(Reading reading) =>
        (reading.Context.StableId ?? reading.Context.Component, reading.Metric);
}
