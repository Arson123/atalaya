using Atalaya.Core;

namespace Atalaya.Windows;

public static class WindowsDisk
{
    /// <summary>Lee el estado de los discos físicos. Devuelve null si falla la consulta.</summary>
    public static IReadOnlyList<WindowsDiskInput>? Read() =>
        Wmi.Query(
            // BusType: 14 = virtual; 15 = virtual respaldado por un archivo.
            "SELECT FriendlyName, SerialNumber, HealthStatus, BusType FROM MSFT_PhysicalDisk "
            + "WHERE BusType <> 14 AND BusType <> 15",
            d =>
            {
                var model = (d["FriendlyName"] as string)?.Trim();
                return new WindowsDiskInput(
                    Id(d),
                    model,
                    Wmi.Number(d["HealthStatus"]),
                    // 7 = USB; 12 = tarjeta SD; 0 = desconocido.
                    Wmi.Number(d["BusType"]) is { } bus and not 0 ? bus is 7 or 12 : null);
            },
            @"root\Microsoft\Windows\Storage");

    /// <summary>Mismo formato que SmartctlEvaluator, para identificar el mismo disco en ambas fuentes.</summary>
    internal static string? Id(System.Management.ManagementBaseObject disk)
    {
        var model = (disk["FriendlyName"] as string)?.Trim();
        var serial = (disk["SerialNumber"] as string)?.Trim();
        return string.IsNullOrEmpty(serial) ? null : $"{model}:{serial}";
    }
}
