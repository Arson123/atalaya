using System.Globalization;
using Atalaya.Core;

namespace Atalaya.App;

public sealed record DisplayComponent(
    string Name,
    HealthStatus? Status,
    string StatusText,
    string Coverage,
    string Reason,
    IReadOnlyList<string> Details);

/// <summary>Textos que muestra la app. No depende de la ventana ni del sistema operativo.</summary>
/// <param name="Message">Aviso si no hay datos recientes; en ese caso, no se muestra ningún componente.</param>
/// <param name="Unmonitored">Partes sin vigilancia, que siempre deben estar visibles.</param>
public sealed record DisplayState(
    HealthStatus Status,
    string StatusText,
    string Coverage,
    string Age,
    string? Message,
    string? Unmonitored,
    IReadOnlyList<DisplayComponent> Components,
    IReadOnlyList<string> Alerts)
{
    // El servicio se actualiza cada minuto como máximo; esto admite que se retrase un ciclo.
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(3);

    public static bool IsUsable(MachineSnapshot? snapshot, DateTimeOffset now) =>
        MachineSnapshot.IsUsable(snapshot, now, MaxAge);

    public static DisplayState Create(MachineSnapshot? snapshot, DateTimeOffset now)
    {
        if (snapshot is null || !IsUsable(snapshot, now))
        {
            return new(
                HealthStatus.Unknown, Labels.Status(HealthStatus.Unknown), "sin datos", "sin datos",
                "No hay datos recientes del servicio de Atalaya. Comprueba que esté instalado y activo.",
                null, [], []);
        }

        return new(
            snapshot.Status,
            Labels.Status(snapshot.Status),
            $"{snapshot.Read} de {snapshot.Expected}",
            DescribeAge(now - snapshot.Timestamp),
            null,
            DescribeUnmonitored(snapshot),
            [.. snapshot.Components.OrderBy(Order).ThenBy(c => Labels.Position(c.Name)).Select(CreateComponent)],
            [.. snapshot.Alerts.OrderByDescending(a => a.Id).Select(DescribeAlert)]);
    }

    private static DisplayComponent CreateComponent(ComponentSnapshot component)
    {
        var readings = component.Readings.OrderBy(Order).ToList();
        var reason = component.Status switch
        {
            null => "Solo hay datos informativos.",
            HealthStatus.Ok => "Sin problemas en los datos leídos.",
            _ => readings[0].Explanation ?? readings[0].Metric,
        };
        if (component.Readings.FirstOrDefault(r => r.Metric == "memory.test.age_days")?.Value is { } days)
            reason += $" Última prueba con resultado: hace {days:0} días. Una prueba limpia no garantiza que la RAM esté sana.";

        return new(
            Labels.Component(component.Name),
            component.Status,
            Labels.Status(component.Status),
            $"{component.Read} de {component.Expected}",
            reason,
            [.. readings.Select(Describe)]);
    }

    // Los problemas van primero, para verlos sin desplazarse; lo que no afecta al equipo va al final.
    private static int Order(ComponentSnapshot component) => component.Status switch
    {
        HealthStatus.Critical => 0,
        HealthStatus.Warning => 1,
        HealthStatus.Unknown => IsUnmonitored(component) ? 4 : 2,
        HealthStatus.Ok => 3,
        _ => 5,
    };

    private static bool IsUnmonitored(ComponentSnapshot component) =>
        component.Status == HealthStatus.Unknown
        && component.Readings.Where(r => r.Status is not null).All(IsLimitation);

    // Lo más grave va primero; las limitaciones conocidas van después de los fallos de lectura.
    private static int Order(SnapshotReading reading) => reading.Status switch
    {
        HealthStatus.Critical => 0,
        HealthStatus.Warning => 1,
        HealthStatus.Unknown => IsLimitation(reading) ? 3 : 2,
        HealthStatus.Ok => 4,
        _ => 5,
    };

    private static bool IsLimitation(SnapshotReading reading) =>
        reading.Reason is UnknownReason.NotSupported or UnknownReason.NoReader;

    private static string Describe(SnapshotReading reading)
    {
        var parts = new List<string> { reading.Metric, Labels.Status(reading.Status) };
        if (reading.Value is { } value)
            parts.Add(string.Create(CultureInfo.CurrentCulture, $"Valor: {value:G29} {reading.Unit}").TrimEnd());
        if (reading.Limit is not null)
            parts.Add($"Límite: {reading.Limit}");
        if (reading.Model is not null)
            parts.Add($"Modelo: {reading.Model}");
        parts.Add($"Fuente: {reading.DataSource}");
        parts.Add($"Fecha: {reading.Timestamp.ToLocalTime():g}");
        if (reading.Explanation is not null)
            parts.Add($"Motivo: {reading.Explanation}");
        return string.Join(" | ", parts);
    }

    private static string? DescribeUnmonitored(MachineSnapshot snapshot)
    {
        var parts = new List<string>();
        var components = snapshot.Components
            .Where(IsUnmonitored)
            .Select(c => Labels.Component(c.Name))
            .ToList();
        if (components.Count > 0)
            parts.Add($"Sin vigilancia: {string.Join(", ", components)}");

        var withoutEccEvents = snapshot.Components.Any(c => c.Name == "memory"
            && c.Readings.Any(r => r.Metric == "whea.47.count_1h" && r.Reason == UnknownReason.NotSupported));
        if (withoutEccEvents)
            parts.Add("La RAM no avisa de sus errores en tiempo real");

        return parts.Count > 0 ? string.Join(". ", parts) : null;
    }

    private static string DescribeAlert(SnapshotAlert alert) =>
        $"{alert.Time.ToLocalTime():g} | {Labels.Status(alert.Severity)} en {Labels.Component(alert.Component)}: "
        + alert.Explanation;

    private static string DescribeAge(TimeSpan age) => age < TimeSpan.FromMinutes(1)
        ? $"hace {Math.Max(0, (int)age.TotalSeconds)} s"
        : $"hace {(int)age.TotalMinutes} min";
}

internal static class Labels
{
    private static readonly string[] Positions =
        ["machine", "disk", "cpu", "memory", "gpu", "battery", "network", "sensors"];

    public static int Position(string name) =>
        Array.IndexOf(Positions, name) is var index and >= 0 ? index : Positions.Length;

    public static string Status(HealthStatus? status) => status switch
    {
        HealthStatus.Ok => "OK",
        HealthStatus.Warning => "WARNING",
        HealthStatus.Critical => "CRITICAL",
        HealthStatus.Unknown => "UNKNOWN",
        _ => "Sin evaluar",
    };

    public static string Component(string name) => name switch
    {
        "disk" => "Discos",
        "cpu" => "CPU",
        "memory" => "RAM",
        "gpu" => "GPU",
        "network" => "Red",
        "battery" => "Batería",
        "sensors" => "Sensores",
        "power" => "Alimentación",
        "machine" => "Tipo de equipo",
        _ => name,
    };
}
