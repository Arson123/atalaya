namespace Atalaya.Core;

/// <summary>Reconoce las máquinas virtuales por el fabricante y el modelo, en Windows y en Linux.</summary>
public static class VirtualMachine
{
    private static readonly string[] VirtualNames =
    [
        "vmware", "virtualbox", "innotek", "qemu", "kvm", "parallels", "bochs", "bhyve",
        "google compute engine", "amazon ec2",
    ];

    /// <summary>No usa HypervisorPresent, que también puede estar activo en un PC físico con Hyper-V o WSL.</summary>
    public static bool? Detect(string? manufacturer, string? model)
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
