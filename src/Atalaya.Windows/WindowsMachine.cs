using Atalaya.Core;

namespace Atalaya.Windows;

public static class WindowsMachine
{
    /// <summary>Indica si es una máquina virtual. Null significa que no se sabe.</summary>
    public static bool? IsVirtual()
    {
        var systems = Wmi.Query(
            "SELECT Manufacturer, Model FROM Win32_ComputerSystem",
            s => (Manufacturer: s["Manufacturer"] as string, Model: s["Model"] as string));
        return systems is [var system] ? IsVirtual(system.Manufacturer, system.Model) : null;
    }

    public static bool? IsVirtual(string? manufacturer, string? model) => VirtualMachine.Detect(manufacturer, model);
}
