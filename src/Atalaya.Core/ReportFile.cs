namespace Atalaya.Core;

/// <summary>Informes que un servicio deja para otro: se reemplazan de una vez y se leen con un tamaño máximo.</summary>
internal static class ReportFile
{
    /// <summary>Reemplaza el informe de una sola vez, para que nunca se lea a medias.</summary>
    public static void Write(string path, string json)
    {
        var temporary = path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            using (var writer = new StreamWriter(stream, leaveOpen: true))
                writer.Write(json);
            // Guarda el contenido en el disco antes de reemplazar el informe anterior.
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Devuelve null si falta, no se puede leer o supera el tamaño máximo.</summary>
    public static string? Read(string path, int maxBytes)
    {
        try
        {
            // FileShare.Delete permite reemplazar el informe mientras se lee.
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > maxBytes)
                return null;

            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
