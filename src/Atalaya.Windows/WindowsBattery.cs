using System.Runtime.InteropServices;
using Atalaya.Core;

namespace Atalaya.Windows;

public static class WindowsBattery
{
    private const string Scope = @"root\WMI";

    /// <summary>Devuelve una lista vacía solo si Windows confirma que no hay batería; null si falla la lectura.</summary>
    public static IReadOnlyList<BatteryInput>? Read()
    {
        var present = GetSystemPowerStatus(out var status) ? IsPresent(status.BatteryFlag) : null;
        if (present != true)
            return present == false ? [] : null;

        var design = Values("BatteryStaticData", "DesignedCapacity");
        var full = Values("BatteryFullChargedCapacity", "FullChargedCapacity");
        var cycles = Values("BatteryCycleCount", "CycleCount");

        // Hay batería, así que una lista vacía o ausente es un fallo.
        if (design is not { Count: > 0 })
            return null;

        // Consulta aparte: si el equipo no ofrece este dato, la capacidad se puede seguir leyendo.
        var ids = Wmi.Query(
            "SELECT InstanceName, UniqueID FROM BatteryStaticData",
            b => (Name: b["InstanceName"] as string, UniqueId: b["UniqueID"] as string),
            Scope);
        // Si la clase no existe, el equipo no ofrece los ciclos: 0 significa «no disponible» (RF-BAT-04).
        var hasNoCycles = Wmi.ClassExists("BatteryCycleCount", Scope) == false;

        return
        [
            .. design.Select(d => new BatteryInput(
                SelectId(ids?.FirstOrDefault(i => i.Name == d.Name).UniqueId, d.Name),
                d.Value,
                Find(full, d.Name),
                hasNoCycles ? 0 : Find(cycles, d.Name))),
        ];
    }

    /// <summary>Si la batería no tiene un ID propio, se usa el de su puerto para distinguirla de otras.</summary>
    public static string? SelectId(string? uniqueId, string? port) =>
        string.IsNullOrWhiteSpace(uniqueId) ? port : uniqueId.Trim();

    /// <summary>False solo si el equipo funciona con batería; null si Windows no lo sabe.</summary>
    public static bool? IsOnAcPower() => GetSystemPowerStatus(out var status) ? IsOnline(status.AcLineStatus) : null;

    /// <summary>Interpreta ACLineStatus: 0 = con batería, 1 = conectado, 255 = no se sabe.</summary>
    public static bool? IsOnline(byte acLineStatus) => acLineStatus switch { 0 => false, 1 => true, _ => null };

    /// <summary>Interpreta BatteryFlag: 128 = sin batería; 255 = no se sabe.</summary>
    public static bool? IsPresent(byte flag) => flag == 255 ? null : (flag & 128) == 0;

    private static IReadOnlyList<(string? Name, decimal? Value)>? Values(string className, string property) =>
        Wmi.Query(
            $"SELECT InstanceName, {property} FROM {className}",
            b => (b["InstanceName"] as string, Wmi.Number(b[property])),
            Scope);

    private static decimal? Find(IReadOnlyList<(string? Name, decimal? Value)>? values, string? name) =>
        values?.FirstOrDefault(v => name is not null && v.Name == name).Value;

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }
}
