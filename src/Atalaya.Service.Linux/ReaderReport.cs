using Atalaya.Core;

namespace Atalaya.Service.Linux;

/// <summary>Datos que el lector con permisos deja para el servicio principal, que los valida como no fiables.</summary>
/// <param name="Smbios">Null si no se pudo leer.</param>
/// <param name="Rasdaemon">Null si no se pudo leer.</param>
public sealed record ReaderReport(DateTimeOffset Time, SmbiosMemoryInput? Smbios, RasdaemonInput? Rasdaemon);

public static class ReaderReportFile
{
    private const int MaxBytes = 1_000_000;

    // Tolera pequeños ajustes del reloj; una fecha más adelantada no es fiable.
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(1);

    /// <summary>Reemplaza el informe de una sola vez, para que nunca se lea a medias.</summary>
    public static void Write(string path, ReaderReport report)
    {
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, PluginOutput.ToJson(report));
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Devuelve null si el informe falta, no es válido, es antiguo o tiene una fecha futura.</summary>
    public static ReaderReport? Read(string path, DateTimeOffset now, TimeSpan maxAge)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > MaxBytes)
                return null;

            using var reader = new StreamReader(stream);
            return PluginOutput.Parse<ReaderReport>(reader.ReadToEnd())?.Value is { } report
                && now - report.Time <= maxAge
                && report.Time - now <= ClockTolerance
                    ? report
                    : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Salida de los lectores que solo puede ejecutar el lector con permisos; null si no hay informe.</summary>
    internal static string? PluginJson(string name, ReaderReport? report) => (name, report) switch
    {
        (_, null) => null,
        (PluginNames.Smbios, _) => PluginOutput.ToJson(report.Smbios),
        (PluginNames.Rasdaemon, _) => PluginOutput.ToJson(report.Rasdaemon),
        _ => null,
    };
}
