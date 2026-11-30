namespace Atalaya.Core;

/// <param name="HealthStatus">0 = correcto, 1 = advertencia, 2 = fallo; null si no se pudo leer.</param>
/// <param name="IsExternal">Null si no se sabe; en ese caso se trata como interno.</param>
public sealed record WindowsDiskInput(string? Id, string? Model, decimal? HealthStatus, bool? IsExternal);

/// <summary>Evalúa el estado que da Windows. Complementa a SMART, pero no sustituye los datos que falten.</summary>
public static class WindowsDiskEvaluator
{
    private const string Metric = "disk.windows_health";

    internal static readonly string[] RequiredMetrics = [Metric];

    /// <param name="disks">Null si falló la lectura.</param>
    public static IReadOnlyList<Reading> Evaluate(
        IReadOnlyList<WindowsDiskInput>? disks, DateTimeOffset now, string collectorVersion, AtalayaConfig config)
    {
        if (disks is null)
            return [Reading.Unknown(Context(null, null), Metric, UnknownReason.ReadFailed)];

        return
        [
            .. disks.Select(disk => disk.HealthStatus is 0 or 1 or 2
                ? Reading.Measured(
                    Context(disk.Id, disk.Model), Metric, disk.HealthStatus.Value, null, null,
                    config.ThresholdFor(Metric, disk.Model))
                : Reading.Unknown(Context(disk.Id, disk.Model), Metric, UnknownReason.ReadFailed)),
        ];

        ReadingContext Context(string? id, string? model) =>
            new("disk", id, model, "MSFT_PhysicalDisk", now, collectorVersion);
    }
}
