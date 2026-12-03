using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;

namespace Atalaya.Windows;

public static class Wmi
{
    /// <summary>Convierte el valor sin cambiar null por cero, como haría Convert.</summary>
    public static decimal? Number(object? value) =>
        value is null ? null : Convert.ToDecimal(value, CultureInfo.InvariantCulture);

    /// <summary>Indica si existe una clase. Null significa que no se pudo comprobar.</summary>
    public static bool? ClassExists(string className, string scope = @"root\CIMV2") =>
        Query($"SELECT * FROM meta_class WHERE __CLASS = '{className}'", _ => true, scope) is { } classes
            ? classes.Count > 0
            : null;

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

    /// <summary>Objetos asociados a otro mediante una clase de asociación. Null si falla la consulta.</summary>
    public static IReadOnlyList<T>? Related<T>(
        ManagementBaseObject source, string relatedClass, string relationshipClass, Func<ManagementBaseObject, T> map)
    {
        if (source is not ManagementObject item)
            return null;

        var options = new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(10), ReturnImmediately = true };
        try
        {
            using var results = item.GetRelated(relatedClass, relationshipClass, null, null, null, null, false, options);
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
