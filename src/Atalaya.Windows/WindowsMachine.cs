namespace Atalaya.Windows;

public static class WindowsMachine
{
    private static readonly string[] VirtualNames =
    [
        "vmware", "virtualbox", "innotek", "qemu", "kvm", "parallels", "bochs", "bhyve",
        "google compute engine", "amazon ec2",
    ];

    /// <summary>Indica si es una máquina virtual. Null significa que no se sabe.</summary>
    public static bool? IsVirtual()
    {
        var systems = Wmi.Query(
            "SELECT Manufacturer, Model FROM Win32_ComputerSystem",
            s => (Manufacturer: s["Manufacturer"] as string, Model: s["Model"] as string));
        return systems is [var system] ? IsVirtual(system.Manufacturer, system.Model) : null;
    }

    /// <summary>No usa HypervisorPresent, que también puede estar activo en un PC físico con Hyper-V o WSL.</summary>
    public static bool? IsVirtual(string? manufacturer, string? model)
    {
        if (string.IsNullOrWhiteSpace(manufacturer) && string.IsNullOrWhiteSpace(model))
            return null;

        var name = $"{manufacturer} {model}";
        return VirtualNames.Any(v => name.Contains(v, StringComparison.OrdinalIgnoreCase))
            || string.Equals(manufacturer?.Trim(), "Xen", StringComparison.OrdinalIgnoreCase)
            // Microsoft también fabrica equipos físicos, como los Surface.
            || (manufacturer?.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) == true
                && model?.Contains("Virtual Machine", StringComparison.OrdinalIgnoreCase) == true);
    }
}
