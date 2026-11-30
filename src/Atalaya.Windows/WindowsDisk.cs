using Atalaya.Core;

namespace Atalaya.Windows;

public static class WindowsDisk
{
    /// <summary>Lee el estado de los discos físicos. Devuelve null si falla la consulta.</summary>
    public static IReadOnlyList<WindowsDiskInput>? Read() =>
        Wmi.Query(
            // BusType: 14 = virtual; 15 = virtual respaldado por un archivo.
            "SELECT FriendlyName, SerialNumber, HealthStatus FROM MSFT_PhysicalDisk WHERE BusType <> 14 AND BusType <> 15",
            d =>
            {
                var model = (d["FriendlyName"] as string)?.Trim();
                var serial = (d["SerialNumber"] as string)?.Trim();
                return new WindowsDiskInput(
                    // Mismo formato que SmartctlEvaluator, para identificar el mismo disco en ambas fuentes.
                    string.IsNullOrEmpty(serial) ? null : $"{model}:{serial}",
                    model,
                    Wmi.Number(d["HealthStatus"]));
            },
            @"root\Microsoft\Windows\Storage");
}
