namespace Atalaya.Core;

public sealed class WindowsRules(AtalayaConfig config, HistoryStore history, string collectorVersion) : ISystemRules
{
    public string SystemName => "Windows";

    public bool ReportsDiskHealth => true;

    public string BatterySource => @"root\WMI";

    public string NetworkSource => "NetAdapter";

    public string RaidSource => "espacios de almacenamiento";

    internal static readonly string[] RequiredMetrics =
        [.. CpuEvaluator.RequiredMetrics, .. MemoryEvaluator.RequiredMetrics];

    public async Task<Func<DateTimeOffset, SystemReadings>> ReadAsync(
        PluginReader plugins, CancellationToken cancellationToken)
    {
        var output = await plugins.ReadAsync<MemoryInput>(PluginNames.Memory, cancellationToken);
        return now =>
        {
            var memory = EventHistory.Merge(
                output?.Value ?? new MemoryInput(null, null, null, null, null, null), history);
            return new(
                [
                    .. MemoryEvaluator.Evaluate(memory, now, collectorVersion, config),
                    .. CpuEvaluator.Evaluate(memory.WheaEvents, memory.FirmwareLimits, now, collectorVersion, config),
                ],
                SensorEvaluator.Evaluate(now, collectorVersion));
        };
    }
}
