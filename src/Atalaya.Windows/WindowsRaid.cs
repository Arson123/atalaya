using Atalaya.Core;

namespace Atalaya.Windows;

/// <summary>Lee los espacios de almacenamiento. No lee el RAID por hardware ni los espejos de discos dinámicos.</summary>
public static class WindowsRaid
{
    private const string Scope = @"root\Microsoft\Windows\Storage";

    /// <summary>Devuelve null si falla la consulta y una lista vacía si no hay espacios de almacenamiento.</summary>
    // shortcut: la consulta de sus discos no se ha podido probar en un equipo con espacios de almacenamiento; probarla
    // cuando haya uno.
    public static IReadOnlyList<RaidVolumeInput>? Read() =>
        Wmi.Query(
            // ObjectId es la clave: hace falta para consultar sus discos.
            "SELECT ObjectId, UniqueId, FriendlyName, ResiliencySettingName, PhysicalDiskRedundancy, HealthStatus "
            + "FROM MSFT_VirtualDisk",
            v => ToVolume(
                v["UniqueId"] as string, v["FriendlyName"] as string, v["ResiliencySettingName"] as string,
                Wmi.Number(v["PhysicalDiskRedundancy"]), Wmi.Number(v["HealthStatus"]),
                // Discos con datos del espacio, según la asociación documentada.
                Wmi.Related(
                    v, "MSFT_PhysicalDisk", "MSFT_VirtualDiskToPhysicalDisk",
                    d => new RaidMemberInput(WindowsDisk.Id(d), true))),
            Scope);

    /// <param name="health">HealthStatus: 0 sano, 1 aviso, 2 no sano y 5 desconocido.</param>
    internal static RaidVolumeInput ToVolume(
        string? id, string? name, string? resiliency, decimal? redundancy, decimal? health,
        IReadOnlyList<RaidMemberInput>? members)
    {
        var state = health switch
        {
            0 => RaidState.Ok,
            1 => RaidState.Degraded,
            2 => RaidState.Failed,
            _ => RaidState.Unknown,
        };
        return new(
            string.IsNullOrWhiteSpace(id) ? null : id,
            string.IsNullOrWhiteSpace(name) ? "?" : name.Trim(),
            string.IsNullOrWhiteSpace(resiliency) ? "?" : resiliency.Trim(),
            redundancy is { } value and >= 0 and <= 16 ? (int)value : null,
            // Windows no dice cuántos discos faltan: solo se sabe que no falta ninguno si está sano.
            state == RaidState.Ok ? 0 : null,
            state,
            members);
    }
}
