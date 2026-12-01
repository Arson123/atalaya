namespace Atalaya.Core;

// shortcut: aún no lee los errores de RAM ni los de Machine Check; añadirlos con la HU-029.
public sealed class LinuxRules(AtalayaConfig config, HistoryStore history, string collectorVersion) : ISystemRules
{
    /// <summary>Umbrales que debe incluir la configuración de Linux.</summary>
    public static IReadOnlyList<string> RequiredMetrics { get; } = [LinuxThrottleEvaluator.Metric];

    public async Task<Func<DateTimeOffset, SystemReadings>> ReadAsync(
        PluginReader plugins, CancellationToken cancellationToken)
    {
        var sensorsTask = plugins.ReadAsync<List<SensorChipInput>>(PluginNames.Sensors, cancellationToken);
        var throttleTask = plugins.ReadAsync<ThrottleInput>(PluginNames.Throttling, cancellationToken);
        await Task.WhenAll(sensorsTask, throttleTask);

        var chips = (await sensorsTask)?.Value;
        var throttling = (await throttleTask)?.Value;
        return now =>
        {
            var sensors = LinuxSensorEvaluator.Evaluate(chips, now, collectorVersion, config, history)
                .ToLookup(r => r.Context.Component);
            return new(
                [
                    NoReader("memory", "memory.errors", now),
                    .. sensors["cpu"],
                    LinuxThrottleEvaluator.Evaluate(throttling, now, collectorVersion, config, history),
                    NoReader("cpu", "cpu.machine_check", now),
                ],
                [.. sensors["sensors"]]);
        };
    }

    /// <summary>Actualiza la fecha una vez al día como máximo, para no escribir en el disco en cada ciclo.</summary>
    internal static DateTimeOffset RefreshDaily(DateTimeOffset? previous, DateTimeOffset now) =>
        previous is { } time && now - time < TimeSpan.FromDays(1) ? time : now;

    private Reading NoReader(string component, string metric, DateTimeOffset now) => Reading.Unknown(
        new(component, null, null, "sin lector", now, collectorVersion), metric, UnknownReason.NoReader);
}
