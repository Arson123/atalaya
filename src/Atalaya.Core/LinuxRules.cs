namespace Atalaya.Core;

public sealed class LinuxRules(AtalayaConfig config, HistoryStore history, string collectorVersion) : ISystemRules
{
    /// <summary>Umbrales que debe incluir la configuración de Linux.</summary>
    public static IReadOnlyList<string> RequiredMetrics { get; } =
        [
            LinuxThrottleEvaluator.Metric, "cpu.mce.uncorrected", "cpu.mce.corrected_1h", "memory.test.failed",
            "memory.missing_modules", "memory.missing_gb", "memory.ue", "memory.ce_24h",
        ];

    public string SystemName => "Linux";

    public bool ReportsDiskHealth => false;

    public string BatterySource => "power_supply";

    public string NetworkSource => "/sys/class/net";

    public string RaidSource => "md";

    public async Task<Func<DateTimeOffset, SystemReadings>> ReadAsync(
        PluginReader plugins, CancellationToken cancellationToken)
    {
        var sensorsTask = plugins.ReadAsync<List<SensorChipInput>>(PluginNames.Sensors, cancellationToken);
        var throttleTask = plugins.ReadAsync<ThrottleInput>(PluginNames.Throttling, cancellationToken);
        var edacTask = plugins.ReadAsync<EdacInput>(PluginNames.Edac, cancellationToken);
        var smbiosTask = plugins.ReadAsync<SmbiosMemoryInput>(PluginNames.Smbios, cancellationToken);
        var rasdaemonTask = plugins.ReadAsync<RasdaemonInput>(PluginNames.Rasdaemon, cancellationToken);
        await Task.WhenAll(sensorsTask, throttleTask, edacTask, smbiosTask, rasdaemonTask);

        var chips = (await sensorsTask)?.Value;
        var throttling = (await throttleTask)?.Value;
        var edac = (await edacTask)?.Value;
        var smbios = (await smbiosTask)?.Value;
        var rasdaemon = (await rasdaemonTask)?.Value;
        return now =>
        {
            var sensors = LinuxSensorEvaluator.Evaluate(chips, now, collectorVersion, config, history)
                .ToLookup(r => r.Context.Component);
            return new(
                [
                    .. LinuxMemoryEvaluator.Evaluate(edac, smbios, now, collectorVersion, config, history),
                    .. sensors["cpu"],
                    LinuxThrottleEvaluator.Evaluate(throttling, now, collectorVersion, config, history),
                    .. MachineCheckEvaluator.Evaluate(rasdaemon, now, collectorVersion, config, history),
                ],
                [.. sensors["sensors"]]);
        };
    }

    /// <summary>Actualiza la fecha una vez al día como máximo, para no escribir en el disco en cada ciclo.</summary>
    internal static DateTimeOffset RefreshDaily(DateTimeOffset? previous, DateTimeOffset now) =>
        previous is { } time && now - time < TimeSpan.FromDays(1) ? time : now;
}
