namespace Atalaya.Core;

public static class UsageServices
{
    public const string Collector = "AtalayaCollector";
    public const string SmartReader = "AtalayaSmartReader";
}

/// <summary>Consumo acumulado de un servicio y sus procesos desde que arrancó.</summary>
/// <param name="ActiveSeconds">No incluye el tiempo en que el equipo estuvo suspendido.</param>
/// <param name="PeakPrivateBytes">Máximo de memoria privada usada a la vez por el servicio y sus procesos.</param>
public sealed record UsageSample(
    string Version,
    DateTimeOffset RunStart,
    decimal ActiveSeconds,
    decimal CpuSeconds,
    decimal PeakPrivateBytes,
    int Processors)
{
    internal bool IsValid =>
        !string.IsNullOrWhiteSpace(Version)
        && ActiveSeconds > 0
        && CpuSeconds >= 0
        && PeakPrivateBytes > 0
        && Processors > 0;
}

/// <param name="CpuPercent">Porcentaje medio de toda la capacidad de CPU del equipo.</param>
public sealed record ServiceUsage(string Service, decimal Hours, decimal CpuPercent, decimal PeakMegabytes);

/// <summary>Resumen de CA-12. Cuando hay varias formas de calcular un valor, usa la menos favorable.</summary>
public sealed record UsageSummary(IReadOnlyList<ServiceUsage> Services)
{
    public const decimal RequiredHours = 168;
    public const decimal MaxCpuPercent = 1;
    public const decimal MaxMegabytes = 200;

    public decimal Hours => Services.Min(s => s.Hours);

    public decimal CpuPercent => Services.Sum(s => s.CpuPercent);

    // Los máximos quizá no coincidieran en el tiempo, pero sumarlos evita quedarse corto.
    public decimal PeakMegabytes => Services.Sum(s => s.PeakMegabytes);

    public bool IsAccepted =>
        Hours >= RequiredHours && CpuPercent < MaxCpuPercent && PeakMegabytes <= MaxMegabytes;

    /// <summary>Devuelve null si falta algún servicio: un dato ausente no es un consumo de cero.</summary>
    public static UsageSummary? Create(IReadOnlyList<(string Service, UsageSample Sample)> runs)
    {
        var services = new List<ServiceUsage>();
        foreach (var name in new[] { UsageServices.Collector, UsageServices.SmartReader })
        {
            var samples = runs.Where(r => r.Service == name).Select(r => r.Sample).ToList();
            if (samples.Count == 0)
                return null;

            services.Add(new(
                name,
                samples.Sum(s => s.ActiveSeconds) / 3600,
                samples.Sum(s => s.CpuSeconds) * 100 / samples.Sum(s => s.ActiveSeconds * s.Processors),
                samples.Max(s => s.PeakPrivateBytes) / (1024 * 1024)));
        }

        return new(services);
    }
}
