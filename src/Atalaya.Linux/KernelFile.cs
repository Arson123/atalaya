using System.Globalization;
using Atalaya.Core;

namespace Atalaya.Linux;

/// <summary>Lee los archivos pequeños en los que el kernel publica sus datos.</summary>
internal static class KernelFile
{
    // Los archivos de sysfs ocupan como máximo una página de memoria.
    private const int MaxCharacters = 4096;

    /// <summary>Devuelve null si no se puede leer o es demasiado grande.</summary>
    public static string? ReadText(string path)
    {
        try
        {
            using var reader = new StreamReader(path);
            var buffer = new char[MaxCharacters + 1];
            var length = reader.ReadBlock(buffer);
            return length > MaxCharacters ? null : new string(buffer, 0, length).Trim();
        }
        catch (Exception e) when (IsReadFailure(e))
        {
            return null;
        }
    }

    public static SourceValue ReadNumber(string path) =>
        long.TryParse(
            ReadText(path), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
            ? number
            : SourceValue.Failed;

    public static bool IsReadFailure(Exception e) => e is IOException or UnauthorizedAccessException;
}
