using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Atalaya.Core;

/// <param name="Status">Null en los datos informativos.</param>
/// <param name="Limit">Límites de Warning y Critical, o null si no hay.</param>
public sealed record SnapshotReading(
    string Metric,
    string? StableId,
    string? Model,
    decimal? Value,
    string? Unit,
    string? Limit,
    HealthStatus? Status,
    UnknownReason? Reason,
    string? Explanation,
    string DataSource,
    DateTimeOffset Timestamp,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Firmware = null);

/// <param name="Status">Null si solo hay datos informativos, por ejemplo con el cable de red desconectado.</param>
public sealed record ComponentSnapshot(
    string Name, HealthStatus? Status, int Read, int Expected, IReadOnlyList<SnapshotReading> Readings);

/// <param name="Id">Número creciente; la app lo usa para no mostrar dos veces el mismo aviso.</param>
public sealed record SnapshotAlert(
    long Id,
    DateTimeOffset Time,
    string Component,
    string? StableId,
    string Metric,
    HealthStatus Severity,
    string Explanation);

/// <summary>Resumen del equipo que el servicio envía a la app.</summary>
public sealed record MachineSnapshot(
    HealthStatus Status,
    int Read,
    int Expected,
    DateTimeOffset Timestamp,
    string CollectorVersion,
    IReadOnlyList<ComponentSnapshot> Components,
    IReadOnlyList<SnapshotAlert> Alerts)
{
    // Todos los equipos tienen estos componentes: si faltan sus datos, es un fallo.
    private static readonly string[] RequiredComponents = ["disk", "cpu", "memory", "sensors"];

    // Tolera pequeños ajustes del reloj; una fecha más adelantada no es fiable.
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(1);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    /// <param name="isVirtualMachine">Null si no se sabe; en ese caso, el equipo no puede salir en OK.</param>
    public static MachineSnapshot Create(
        IEnumerable<Reading> readings,
        bool? isVirtualMachine,
        DateTimeOffset now,
        string collectorVersion,
        IReadOnlyList<SnapshotAlert>? alerts = null)
    {
        var all = Complete(readings, isVirtualMachine, now, collectorVersion);
        var summaries = new List<HealthSummary>();
        var components = new List<ComponentSnapshot>();
        foreach (var group in all.GroupBy(r => r.Context.Component))
        {
            var indicators = group.Select(r => r.Indicator).OfType<Indicator>().ToList();
            var summary = indicators.Count > 0 ? Rollup.Component(indicators) : null;
            if (summary is not null)
                summaries.Add(summary);

            components.Add(new(
                group.Key, summary?.Status, summary?.Read ?? 0, summary?.Expected ?? 0,
                [.. group.Select(ToSnapshot)]));
        }

        var machine = Rollup.Machine(summaries, isVirtualMachine == true);
        return new(
            machine.Status, machine.Read, machine.Expected, now, collectorVersion, components, alerts ?? []);
    }

    /// <summary>Añade como Unknown lo que falte. Si la lista ya está completa, no la cambia.</summary>
    internal static IReadOnlyList<Reading> Complete(
        IEnumerable<Reading> readings, bool? isVirtualMachine, DateTimeOffset now, string collectorVersion)
    {
        var all = readings.ToList();
        foreach (var name in RequiredComponents)
        {
            if (!all.Any(r => r.Context.Component == name && r.Indicator is not null))
                all.Add(Unknown(name, $"{name}.read", UnknownReason.ReadFailed));
        }

        if (isVirtualMachine != false && all.All(r => r.Context.Component != "machine"))
        {
            all.Add(Unknown(
                "machine", "machine.type",
                isVirtualMachine is null ? UnknownReason.ReadFailed : UnknownReason.VirtualMachine));
        }

        return all;

        Reading Unknown(string component, string metric, UnknownReason reason) => Reading.Unknown(
            new ReadingContext(component, component, null, "Atalaya", now, collectorVersion), metric, reason);
    }

    /// <summary>Estado que debe mostrar la app: sin datos recientes y válidos, siempre Unknown.</summary>
    public static HealthStatus StatusToShow(MachineSnapshot? snapshot, DateTimeOffset now, TimeSpan maxAge) =>
        IsUsable(snapshot, now, maxAge) ? snapshot!.Status : HealthStatus.Unknown;

    /// <summary>Indica si el resumen existe, es reciente y no tiene una fecha futura.</summary>
    public static bool IsUsable(MachineSnapshot? snapshot, DateTimeOffset now, TimeSpan maxAge) =>
        snapshot is not null && now - snapshot.Timestamp <= maxAge && snapshot.Timestamp - now <= ClockTolerance;

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    /// <summary>Devuelve null si el contenido no es válido.</summary>
    public static MachineSnapshot? Parse(string json)
    {
        try
        {
            var snapshot = JsonSerializer.Deserialize<MachineSnapshot>(json, Options);
            return snapshot?.IsValid() == true ? snapshot : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // System.Text.Json no comprueba los valores null dentro de las listas.
    private bool IsValid() =>
        Read >= 0
        && Read <= Expected
        && Components.Count > 0
        && Alerts.All(a => a is not null)
        && Components.All(c => c is not null && c.Readings.All(r => r is not null));

    private static SnapshotReading ToSnapshot(Reading reading) => new(
        reading.Metric,
        reading.Context.StableId,
        reading.Context.Model,
        reading.Value,
        reading.Unit,
        Describe(reading.ManufacturerThreshold, reading.ConfiguredThreshold),
        reading.Indicator?.Status,
        reading.Indicator?.Reason,
        reading.Explanation,
        reading.Context.DataSource,
        reading.Context.Timestamp,
        reading.Context.Firmware);

    private static string? Describe(params Threshold?[] thresholds)
    {
        var limits = thresholds
            .OfType<Threshold>()
            .SelectMany(t => new[] { t.Warning, t.Critical }
                .OfType<decimal>()
                .Select(l => string.Create(CultureInfo.InvariantCulture, $"{t.Operator.Symbol()} {l:G29}")))
            .ToList();
        return limits.Count > 0 ? string.Join(" / ", limits) : null;
    }
}
