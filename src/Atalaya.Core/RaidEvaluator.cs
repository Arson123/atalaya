namespace Atalaya.Core;

public enum RaidState
{
    Ok,
    Degraded,
    Failed,
    Unknown,
}

/// <param name="DiskId">ID del disco («modelo:serie»), o null si no se pudo identificar.</param>
/// <param name="IsActive">False si es de reserva o ya no forma parte activa del volumen.</param>
public sealed record RaidMemberInput(string? DiskId, bool IsActive);

/// <param name="Id">ID estable del volumen, o null si no lo tiene.</param>
/// <param name="Level">Tipo de RAID o de protección, como lo da el sistema.</param>
/// <param name="Redundancy">Discos que pueden fallar sin perder datos con el volumen completo; null si no se sabe.</param>
/// <param name="Missing">Discos que faltan; null si no se sabe.</param>
/// <param name="Members">Null si no se pudieron leer.</param>
public sealed record RaidVolumeInput(
    string? Id,
    string Name,
    string Level,
    int? Redundancy,
    int? Missing,
    RaidState State,
    IReadOnlyList<RaidMemberInput>? Members);

/// <summary>
/// RG-04: un disco en Critical dentro de un volumen que sigue protegido cuenta como Warning en el resumen, al estilo de
/// HealthRollup de Redfish. El disco conserva su estado, su motivo y su alerta.
/// </summary>
public static class RaidEvaluator
{
    private const string Component = "disk";

    /// <param name="volumes">Null si falló la lectura; vacío si no hay RAID.</param>
    /// <param name="disks">Lecturas de los discos.</param>
    public static IReadOnlyList<Reading> Evaluate(
        IReadOnlyList<RaidVolumeInput>? volumes,
        IReadOnlyList<Reading> disks,
        DateTimeOffset now,
        string collectorVersion,
        string source)
    {
        if (volumes is null)
        {
            var context = new ReadingContext(Component, "raid", null, source, now, collectorVersion);
            return [.. disks, Reading.Unknown(context, "raid.read", UnknownReason.ReadFailed)];
        }

        if (volumes.Count == 0)
            return disks;

        var statusById = disks
            .Where(r => r.Context.Component == Component && r.Context.StableId is not null && r.Indicator is not null)
            .GroupBy(r => r.Context.StableId!)
            .ToDictionary(g => g.Key, g => Rollup.Component([.. g.Select(r => r.Indicator!)]).Status);

        var volumeReadings = new List<Reading>();
        var protectedDisks = new HashSet<string>();
        var unprotectedDisks = new HashSet<string>();
        foreach (var volume in volumes)
        {
            var (reading, isProtected) = EvaluateVolume(volume, statusById, now, collectorVersion, source);
            volumeReadings.Add(reading);
            foreach (var id in (volume.Members ?? []).Where(m => m.IsActive).Select(m => m.DiskId).OfType<string>())
                (isProtected ? protectedDisks : unprotectedDisks).Add(id);
        }

        // Un disco solo se matiza si todos sus volúmenes siguen protegidos.
        protectedDisks.ExceptWith(unprotectedDisks);
        return
        [
            .. disks.Select(r => r.Context.Component == Component
                && r.Context.StableId is { } id && protectedDisks.Contains(id)
                && r.Indicator?.Status == HealthStatus.Critical
                    ? r.ProtectedByRedundancy()
                    : r),
            .. volumeReadings,
        ];
    }

    private static (Reading Reading, bool IsProtected) EvaluateVolume(
        RaidVolumeInput volume,
        Dictionary<string, HealthStatus> statusById,
        DateTimeOffset now,
        string collectorVersion,
        string source)
    {
        const string metric = "raid.volume";
        var context = new ReadingContext(
            Component, volume.Id, $"{volume.Name} ({volume.Level})", source, now, collectorVersion);
        if (volume.Members is null)
            return (Reading.Unknown(context, metric, UnknownReason.ReadFailed), false);

        var members = volume.Members.Where(m => m.IsActive)
            .Select(m => m.DiskId is { } id && statusById.TryGetValue(id, out var status) ? status : HealthStatus.Unknown)
            .ToList();
        var critical = members.Count(s => s == HealthStatus.Critical);
        // Un disco ilegible también podría estar fallando: no cuenta como protección.
        var atRisk = critical + members.Count(s => s == HealthStatus.Unknown);
        // Sin saber cuántos discos faltan, no se puede afirmar que siga protegido.
        var remaining = volume.State == RaidState.Failed || volume.Redundancy is null || volume.Missing is null
            ? 0
            : Math.Max(0, volume.Redundancy.Value - volume.Missing.Value);

        Reading Reported(HealthStatus status, string cause) =>
            Reading.Reported(context, metric, status, remaining, "discos que pueden fallar", cause);

        if (volume.State == RaidState.Failed)
            return (Reported(HealthStatus.Critical, "el volumen está inactivo o roto"), false);
        if (critical > 0 && atRisk > remaining)
        {
            return (Reported(
                HealthStatus.Critical,
                $"{critical} disco(s) en Critical y {atRisk - critical} sin leer; el volumen solo puede perder {remaining}"),
                false);
        }

        if (critical > 0)
        {
            return (Reported(
                HealthStatus.Warning,
                $"{critical} disco(s) en Critical; el volumen sigue protegido (puede fallar {remaining} disco(s))"),
                true);
        }

        if (volume.State == RaidState.Degraded)
        {
            var missing = volume.Missing is { } count and > 0 ? $"le faltan {count} disco(s)" : "el sistema indica que no está sano";
            return (Reported(HealthStatus.Warning, $"volumen degradado: {missing}"), false);
        }

        if (members.Contains(HealthStatus.Warning))
            return (Reported(HealthStatus.Warning, "algún disco del volumen está en Warning"), false);
        if (volume.State == RaidState.Unknown || members.Contains(HealthStatus.Unknown))
            return (Reading.Unknown(context, metric, UnknownReason.ReadFailed), false);

        return (Reported(HealthStatus.Ok, "volumen completo"), false);
    }
}
