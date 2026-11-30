namespace Atalaya.Core;

/// <summary>
/// Informe que el lector SMART deja para el servicio principal, que lo valida como cualquier dato no fiable.
/// </summary>
/// <param name="Results">Null si falló la detección de discos; vacío si no se detectó ninguno.</param>
/// <param name="Usage">Consumo del lector, o null si no se pudo medir. No afecta a los datos de los discos.</param>
public sealed record SmartReport(
    DateTimeOffset Time, IReadOnlyList<SmartctlResult>? Results, UsageSample? Usage = null)
{
    public const int MaxBytes = 16_000_000;

    // Tolera pequeños ajustes del reloj; una fecha más adelantada no es fiable.
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(1);

    /// <summary>Reemplaza el informe de una sola vez, para que nunca se lea a medias.</summary>
    public static void Write(string path, SmartReport report)
    {
        var temporary = path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            using (var writer = new StreamWriter(stream, leaveOpen: true))
                writer.Write(StrictJson.Serialize(report));
            // Guarda el contenido en el disco antes de reemplazar el informe anterior.
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Devuelve null si el informe falta, no es válido, es antiguo o tiene una fecha futura.</summary>
    public static SmartReport? Read(string path, DateTimeOffset now, TimeSpan maxAge)
    {
        string json;
        try
        {
            // FileShare.Delete permite reemplazar el informe mientras se lee.
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxBytes)
                return null;

            using var reader = new StreamReader(stream);
            json = reader.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return StrictJson.Parse<SmartReport>(json) is { } report
            && now - report.Time <= maxAge
            && report.Time - now <= ClockTolerance
            // Solo una lectura correcta puede incluir datos.
            && report.Results?.All(r => (r.Outcome == SmartctlOutcome.Read) == (r.Json is not null)) != false
                ? report
                : null;
    }
}
