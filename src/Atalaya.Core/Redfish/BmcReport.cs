namespace Atalaya.Core.Redfish;

/// <summary>
/// Informe que el servicio del BMC deja para el servicio principal, que lo valida como cualquier dato no fiable. Nunca
/// contiene la credencial.
/// </summary>
/// <param name="Error">Motivo por el que no se pudo leer el BMC; null si se leyó.</param>
/// <param name="Resources">Null si hubo un error.</param>
/// <param name="Log">Null si hubo un error.</param>
public sealed record BmcReport(
    DateTimeOffset Time,
    string? Error,
    bool Complete,
    bool LogTruncated,
    IReadOnlyList<RedfishResource>? Resources,
    IReadOnlyList<RedfishLogEntry>? Log)
{
    public const int MaxBytes = 16_000_000;

    // Igual que el informe SMART: tolera pequeños ajustes del reloj.
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(1);

    public static BmcReport From(DateTimeOffset time, RedfishWalk walk) =>
        walk.Error is { } error
            ? new(time, error, false, false, null, null)
            : new(time, null, walk.Complete, walk.LogTruncated, walk.Resources, walk.Log);

    public static void Write(string path, BmcReport report) => ReportFile.Write(path, StrictJson.Serialize(report));

    /// <summary>Devuelve null si el informe falta, no es válido, es antiguo o tiene una fecha futura.</summary>
    public static BmcReport? Read(string path, DateTimeOffset now, TimeSpan maxAge) =>
        ReportFile.Read(path, MaxBytes) is { } json
        && StrictJson.Parse<BmcReport>(json) is { } report
        && now - report.Time <= maxAge
        && report.Time - now <= ClockTolerance
        && (report.Error is null) == (report.Resources is not null && report.Log is not null)
            ? report
            : null;
}
