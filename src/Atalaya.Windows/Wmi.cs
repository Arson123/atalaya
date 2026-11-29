using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;

namespace Atalaya.Windows;

public static class Wmi
{
    /// <summary>Convierte el valor sin cambiar null por cero, como haría Convert.</summary>
    public static decimal? Number(object? value) =>
        value is null ? null : Convert.ToDecimal(value, CultureInfo.InvariantCulture);

    /// <summary>Devuelve los elementos, o null si falla la consulta. Una lista vacía es una lectura válida.</summary>
    public static IReadOnlyList<T>? Query<T>(
        string query, Func<ManagementBaseObject, T> map, string scope = @"root\CIMV2")
    {
        // El tiempo límite de WMI se aplica a cada resultado; el proceso hijo limitará toda la lectura.
        var options = new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(10), ReturnImmediately = true };

        try
        {
            using var searcher = new ManagementObjectSearcher(
                new ManagementScope(scope), new ObjectQuery(query), options);
            using var results = searcher.Get();
            var items = new List<T>();
            foreach (var result in results)
            {
                using (result)
                    items.Add(map(result));
            }

            return items;
        }
        catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
