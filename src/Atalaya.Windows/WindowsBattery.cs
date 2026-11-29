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
        // shortcut: InstanceName identifica el puerto de la batería; usar su número de serie al probar en un portátil.
        return design is { Count: > 0 }
            ? [.. design.Select(d => new BatteryInput(d.Name, d.Value, Find(full, d.Name), Find(cycles, d.Name)))]
            : null;
    }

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
