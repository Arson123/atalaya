using System.Globalization;
using Atalaya.Core;

namespace Atalaya.App;

/// <summary>Un dato con problema, contado en palabras claras.</summary>
/// <param name="Model">Distingue, por ejemplo, dos discos con el mismo problema.</param>
/// <param name="Note">El motivo sin la parte técnica, o null si no aporta nada.</param>
public sealed record DisplayProblem(
    string Title, string? Model, HealthStatus? Status, string StatusText, string? Value, string? Limit, string? Note);

/// <summary>Un dato con todos sus campos técnicos, para el detalle técnico.</summary>
public sealed record DisplayDetail(
    string Metric, string Status, string? Value, string? Limit, string? Model, string Source, string Date, string? Reason);

/// <param name="IsUnmonitored">Solo tiene datos que Atalaya no puede leer en este equipo.</param>
/// <param name="Summary">Una línea para la lista de componentes.</param>
/// <param name="OkCount">Datos correctos o informativos, que no se muestran uno a uno.</param>
public sealed record DisplayComponent(
    string Name,
    HealthStatus? Status,
    string StatusText,
    bool IsUnmonitored,
    string Coverage,
    string Summary,
    IReadOnlyList<DisplayProblem> Problems,
    int OkCount,
    IReadOnlyList<DisplayDetail> Details);

/// <summary>Textos que muestra la app. No depende de la ventana ni del sistema operativo.</summary>
/// <param name="Headline">Frase principal, por ejemplo «Revisa la RAM».</param>
/// <param name="Subline">Cuántos componentes necesitan atención, o null si ninguno.</param>
/// <param name="Message">Aviso si no hay datos recientes; en ese caso, no se muestra ningún componente.</param>
/// <param name="Unmonitored">Partes sin vigilancia, que siempre deben estar visibles.</param>
public sealed record DisplayState(
    HealthStatus Status,
    string StatusText,
    string Headline,
    string? Subline,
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
                HealthStatus.Unknown, Labels.Status(HealthStatus.Unknown), "Sin datos del servicio", null, "sin datos",
                "sin datos", "No hay datos recientes del servicio de Atalaya. Comprueba que esté instalado y activo.",
                null, [], []);
        }

        var components = snapshot.Components.OrderBy(Order).ThenBy(c => Labels.Position(c.Name)).ToList();
        var attention = components
            .Where(c => c.Status is HealthStatus.Critical or HealthStatus.Warning or HealthStatus.Unknown && !IsUnmonitored(c))
            .Count();
        return new(
            snapshot.Status,
            Labels.Status(snapshot.Status),
            DescribeHeadline(snapshot.Status, components),
            attention switch
            {
                0 => null,
                1 => "1 componente necesita atención",
                _ => $"{attention} componentes necesitan atención",
            },
            $"{snapshot.Read} de {snapshot.Expected} datos leídos",
            DescribeAge(now - snapshot.Timestamp),
            null,
            DescribeUnmonitored(snapshot),
            [.. components.Select(CreateComponent)],
            [.. snapshot.Alerts.OrderByDescending(a => a.Id).Select(DescribeAlert)]);
    }

    private static string DescribeHeadline(HealthStatus status, IReadOnlyList<ComponentSnapshot> components)
    {
        var names = components.Where(c => c.Status == status).Select(c => Labels.Component(c.Name)).ToList();
        return status switch
        {
            HealthStatus.Ok => "Todo bien",
            HealthStatus.Critical => $"Problema grave en {Join(names)}",
            HealthStatus.Warning when names.Count == 1 => $"Revisa {Labels.WithArticle(names[0])}",
            HealthStatus.Warning => $"Revisa {names.Count} componentes: {Join(names)}",
            _ => "Atalaya no puede confirmar el estado",
        };
    }

    private static string Join(IReadOnlyList<string> names) =>
        names.Count == 1 ? names[0] : $"{string.Join(", ", names.Take(names.Count - 1))} y {names[^1]}";

    private static DisplayComponent CreateComponent(ComponentSnapshot component)
    {
        var readings = component.Readings.OrderBy(Order).ToList();
        var problems = readings
            .Where(r => r.Status is HealthStatus.Critical or HealthStatus.Warning or HealthStatus.Unknown)
            .Select(CreateProblem)
            .ToList();

        var summary = component.Status switch
        {
            null => "Solo hay datos informativos.",
            HealthStatus.Ok => "Sin problemas en los datos leídos.",
            _ => $"{problems[0].Title}: {problems[0].Value ?? problems[0].StatusText.ToLowerInvariant()}",
        };
        if (component.Readings.FirstOrDefault(r => r.Metric == "memory.test.age_days")?.Value is { } days)
            summary += $" Última prueba con resultado: hace {days:0} días. Una prueba limpia no garantiza que la RAM esté sana.";

        var isUnmonitored = IsUnmonitored(component);
        return new(
            Labels.Component(component.Name),
            component.Status,
            isUnmonitored ? Labels.Unmonitored : Labels.Status(component.Status),
            isUnmonitored,
            $"{component.Read} de {component.Expected} datos leídos",
            summary,
            problems,
            readings.Count - problems.Count,
            [.. readings.Select(CreateDetail)]);
    }

    private static DisplayProblem CreateProblem(SnapshotReading reading) => new(
        MetricText.Title(reading.Metric),
        reading.Model,
        reading.Status,
        IsLimitation(reading) ? Labels.Unmonitored : Labels.Status(reading.Status),
        FormatValue(reading),
        PlainLimit(reading.Limit),
        PlainNote(reading));

    /// <summary>
    /// «&gt;= 2» pasa a «2 o más». Los límites llegan en formato invariante («&gt; 0 / &gt; 10»); lo que no se reconoce se
    /// deja tal cual.
    /// </summary>
    internal static string? PlainLimit(string? limit) => limit is null ? null : string.Join(" · ", limit.Split(" / ").Select(part =>
    {
        var pieces = part.Split(' ', 2);
        if (pieces.Length != 2
            || !decimal.TryParse(pieces[1], NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
        {
            return part;
        }

        var value = number.ToString("G29", CultureInfo.CurrentCulture);
        return pieces[0] switch
        {
            ">" => $"más de {value}",
            ">=" => $"{value} o más",
            "<" => $"menos de {value}",
            "<=" => $"{value} o menos",
            _ => part,
        };
    }));

    private static DisplayDetail CreateDetail(SnapshotReading reading) => new(
        reading.Metric,
        Labels.Technical(reading.Status),
        FormatValue(reading),
        reading.Limit,
        reading.Model,
        reading.DataSource,
        reading.Timestamp.ToLocalTime().ToString("g", CultureInfo.CurrentCulture),
        reading.Explanation);

    private static string? FormatValue(SnapshotReading reading) => reading.Value is { } value
        ? string.Create(CultureInfo.CurrentCulture, $"{value:G29} {reading.Unit}").TrimEnd()
        : null;

    /// <summary>
    /// Quita del motivo la parte técnica («métrica = valor», el límite y la fuente), que ya se muestra aparte, y deja
    /// la causa y las notas.
    /// </summary>
    internal static string? PlainNote(SnapshotReading reading)
    {
        if (reading.Explanation is not { } explanation)
            return null;

        var parts = explanation.Split("; ").ToList();
        if (parts[0].StartsWith($"{reading.Metric} =", StringComparison.Ordinal))
            parts.RemoveAt(0);
        else if (parts[0].StartsWith($"{reading.Metric}: ", StringComparison.Ordinal))
            parts[0] = parts[0][(reading.Metric.Length + 2)..];

        var notes = parts
            .Where(p => !p.StartsWith("límite:", StringComparison.Ordinal) && !p.StartsWith("fuente:", StringComparison.Ordinal))
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .Select(p => char.ToUpper(p[0], CultureInfo.CurrentCulture) + p[1..])
            .ToList();
        return notes.Count == 0 ? null : string.Join(". ", notes).TrimEnd('.') + ".";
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
        $"{alert.Time.ToLocalTime():g} · {Labels.Status(alert.Severity)} en {Labels.Component(alert.Component)}: "
        + alert.Explanation;

    private static string DescribeAge(TimeSpan age) => age < TimeSpan.FromMinutes(1)
        ? $"hace {Math.Max(0, (int)age.TotalSeconds)} s"
        : $"hace {(int)age.TotalMinutes} min";
}

internal static class Labels
{
    public const string Unmonitored = "Sin vigilancia";

    private static readonly string[] Positions =
        ["machine", "disk", "cpu", "memory", "gpu", "battery", "network", "sensors"];

    public static int Position(string name) =>
        Array.IndexOf(Positions, name) is var index and >= 0 ? index : Positions.Length;

    /// <summary>Palabras claras de la ventana y de los avisos.</summary>
    public static string Status(HealthStatus? status) => status switch
    {
        HealthStatus.Ok => "Bien",
        HealthStatus.Warning => "Atención",
        HealthStatus.Critical => "Grave",
        HealthStatus.Unknown => "Sin datos",
        _ => "Informativo",
    };

    /// <summary>Nombres de RG-01, que usan el README, los registros y Prometheus. Solo en el detalle técnico.</summary>
    public static string Technical(HealthStatus? status) => status switch
    {
        HealthStatus.Ok => "OK",
        HealthStatus.Warning => "Warning",
        HealthStatus.Critical => "Critical",
        HealthStatus.Unknown => "Unknown",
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

    public static string WithArticle(string component) => component switch
    {
        "Discos" => "los discos",
        "Sensores" => "los sensores",
        "CPU" => "la CPU",
        "RAM" => "la RAM",
        "GPU" => "la GPU",
        "Red" => "la red",
        "Batería" => "la batería",
        "Alimentación" => "la alimentación",
        "Tipo de equipo" => "el tipo de equipo",
        _ => component,
    };
}
