using System.Globalization;
using Atalaya.Core;

namespace Atalaya.Service.Linux;

/// <summary>Comprueba que solo root pueda cambiar un programa que se ejecuta con permisos.</summary>
public static class Protection
{
    /// <summary>
    /// El programa y todas sus carpetas deben pertenecer a root, sin escritura para otros y sin enlaces. Si un usuario
    /// pudiera reemplazar smartctl, conseguiría los permisos del lector.
    /// </summary>
    public static async Task<bool> IsProtectedAsync(string path, CancellationToken cancellationToken)
    {
        var parts = new List<string> { path };
        for (var folder = Path.GetDirectoryName(path); folder is not null; folder = Path.GetDirectoryName(folder))
            parts.Insert(0, folder);

        // stat no sigue los enlaces: si hay uno, lo indica como «symbolic link».
        var result = await ProcessRunner.RunAsync(
            "/usr/bin/stat", ["--format=%u %a %F", "--", .. parts], TimeSpan.FromSeconds(10), 100_000,
            cancellationToken);
        return result is { ExitCode: 0 }
            && IsProtected(result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries), parts.Count);
    }

    /// <param name="statLines">Una línea por carpeta, del principio al final, y la última del programa.</param>
    internal static bool IsProtected(IReadOnlyList<string> statLines, int expectedLines)
    {
        if (statLines.Count != expectedLines)
            return false;

        for (var i = 0; i < statLines.Count; i++)
        {
            var fields = statLines[i].Split(' ', 3);
            var expectedType = i == statLines.Count - 1 ? "regular file" : "directory";
            if (fields.Length != 3
                || fields[0] != "0"
                || !int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out _)
                || fields[2] != expectedType
                // Permisos en octal: el grupo y los demás no pueden escribir.
                || (Convert.ToInt32(fields[1], 8) & 0b000_010_010) != 0)
            {
                return false;
            }
        }

        return true;
    }
}
