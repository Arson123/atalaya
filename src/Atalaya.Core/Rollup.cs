namespace Atalaya.Core;

public sealed record HealthSummary(HealthStatus Status, int Read, int Expected, bool AffectsParent);

public static class Rollup
{
    public static HealthSummary Component(IReadOnlyCollection<Indicator> indicators)
    {
        var relevant = indicators.Where(i => !i.IsKnownLimitation)
            .Select(i => i.IsProtectedByRedundancy && i.Status == HealthStatus.Critical ? HealthStatus.Warning : i.Status)
            .ToList();

        return new HealthSummary(
            Worst(relevant),
            Read: indicators.Count(i => i.Status != HealthStatus.Unknown),
            Expected: indicators.Count,
            // Sin indicadores no hay una limitación confirmada, así que afecta al equipo.
            AffectsParent: relevant.Count > 0 || indicators.Count == 0);
    }

    public static HealthSummary Machine(
        IReadOnlyCollection<HealthSummary> components, bool isVirtualMachine = false)
    {
        var status = isVirtualMachine
            ? HealthStatus.Unknown
            : Worst(components.Where(c => c.AffectsParent).Select(c => c.Status).ToList());

        return new HealthSummary(
            status, components.Sum(c => c.Read), components.Sum(c => c.Expected), AffectsParent: true);
    }

    private static HealthStatus Worst(IReadOnlyCollection<HealthStatus> statuses) =>
        statuses.Contains(HealthStatus.Critical) ? HealthStatus.Critical
        : statuses.Contains(HealthStatus.Warning) ? HealthStatus.Warning
        : statuses.Count == 0 || statuses.Contains(HealthStatus.Unknown) ? HealthStatus.Unknown
        : HealthStatus.Ok;
}
