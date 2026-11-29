using Atalaya.Core;

namespace Atalaya.Windows;

public static class WindowsGpu
{
    /// <summary>Devuelve las GPU NVIDIA (null si falla la lectura) y el número de GPU de otros fabricantes.</summary>
    public static (IReadOnlyList<GpuInput>? Nvidia, int Others) Read()
    {
        var ids = Wmi.Query("SELECT PNPDeviceID FROM Win32_VideoController", c => c["PNPDeviceID"] as string);
        if (ids is null)
            return (null, 0);

        // Los adaptadores virtuales no usan PCI. VEN_10DE identifica a NVIDIA.
        var physical = ids.Where(id => id?.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) == true).ToList();
        var nvidia = physical.Count(id => id!.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase));
        var others = physical.Count - nvidia;
        if (nvidia == 0)
            return ([], others);

        var gpus = Nvml.Read();
        // Si NVML muestra menos GPU que Windows, las que faltan son fallos de lectura.
        return (
            gpus is null ? null : [.. gpus, .. Enumerable.Repeat(Nvml.Unreadable, Math.Max(0, nvidia - gpus.Count))],
            others);
    }
}
