using System.Globalization;
using System.Text;
using System.Text.Json;
using Atalaya.Core;

namespace Atalaya.Console;

/// <summary>
/// Análisis de la flota por modelo, firmware y lote (RNF-HIS-03). Un equipo sin datos recientes nunca cuenta como OK.
/// </summary>
internal static class ConsoleReport
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);

    private sealed record Unit(string Agent, string Component, string? Model, string? Firmware, HealthStatus Status);

    /// <param name="by">agents, model, firmware o lote.</param>
    /// <param name="format">text, csv o json.</param>
    public static string Build(IReadOnlyList<AgentInfo> agents, string by, DateTimeOffset now, string format)
    {
        var (columns, rows) = by switch
        {
            "agents" => AgentRows(agents, now),
            "model" => UnitRows(agents, now, withFirmware: false),
            "firmware" => UnitRows(agents, now, withFirmware: true),
            "lote" => LoteRows(agents, now),
            _ => throw new ArgumentException("Usa --by agents, model, firmware o lote.", nameof(by)),
        };
        return format switch
        {
            "text" => Text(columns, rows),
            "csv" => Csv(columns, rows),
            "json" => Json(columns, rows),
            _ => throw new ArgumentException("Usa --format text, csv o json.", nameof(format)),
        };
    }

    private static (string[], List<object[]>) AgentRows(IReadOnlyList<AgentInfo> agents, DateTimeOffset now) => (
        ["name", "lote", "status", "read", "expected", "lastReceived"],
        [
            .. agents.Select(agent =>
            {
                var snapshot = Fresh(agent, now);
                var status = agent.Revoked ? "revocado" : snapshot?.Status.ToString() ?? "sin datos";
                return new object[]
                {
                    agent.Name, agent.Lote, status, snapshot?.Read ?? 0, snapshot?.Expected ?? 0,
                    agent.LastReceived?.ToString("O", CultureInfo.InvariantCulture) ?? "",
                };
            }),
        ]);

    private static (string[], List<object[]>) UnitRows(IReadOnlyList<AgentInfo> agents, DateTimeOffset now, bool withFirmware)
    {
        var units = agents.SelectMany(agent => Fresh(agent, now) is { } snapshot ? Units(agent.Name, snapshot) : []).ToList();
        string[] columns = withFirmware
            ? ["component", "model", "firmware", "units", "agents", "ok", "warning", "critical", "unknown"]
            : ["component", "model", "units", "agents", "ok", "warning", "critical", "unknown"];
        var rows = units
            .GroupBy(u => (u.Component, u.Model, Firmware: withFirmware ? u.Firmware ?? "?" : null))
            .OrderBy(g => g.Key.Component, StringComparer.Ordinal)
            .ThenBy(g => g.Key.Model, StringComparer.Ordinal)
            .ThenBy(g => g.Key.Firmware, StringComparer.Ordinal)
            .Select(g =>
            {
                List<object> row = [g.Key.Component, g.Key.Model!];
                if (withFirmware)
                    row.Add(g.Key.Firmware!);
                row.AddRange(
                [
                    g.Count(), g.Select(u => u.Agent).Distinct().Count(),
                    g.Count(u => u.Status == HealthStatus.Ok), g.Count(u => u.Status == HealthStatus.Warning),
                    g.Count(u => u.Status == HealthStatus.Critical), g.Count(u => u.Status == HealthStatus.Unknown),
                ]);
                return row.ToArray();
            })
            .ToList();
        return (columns, rows);
    }

    private static (string[], List<object[]>) LoteRows(IReadOnlyList<AgentInfo> agents, DateTimeOffset now) => (
        ["lote", "agents", "noData", "ok", "warning", "critical", "unknown"],
        [
            .. agents.Where(a => !a.Revoked)
                .GroupBy(a => a.Lote)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g =>
                {
                    var statuses = g.Select(a => Fresh(a, now)?.Status).ToList();
                    return new object[]
                    {
                        g.Key, statuses.Count, statuses.Count(s => s is null),
                        statuses.Count(s => s == HealthStatus.Ok), statuses.Count(s => s == HealthStatus.Warning),
                        statuses.Count(s => s == HealthStatus.Critical), statuses.Count(s => s == HealthStatus.Unknown),
                    };
                }),
        ]);

    /// <summary>Último estado si es reciente y válido; si no, null («sin datos»).</summary>
    private static MachineSnapshot? Fresh(AgentInfo agent, DateTimeOffset now) =>
        !agent.Revoked && agent.LastReceived is { } received && now - received <= MaxAge && agent.Snapshot is { } json
            ? MachineSnapshot.Parse(json)
            : null;

    /// <summary>Cada componente con modelo es una unidad: un disco, un módulo, una GPU… con su peor estado.</summary>
    private static IEnumerable<Unit> Units(string agent, MachineSnapshot snapshot) =>
        snapshot.Components.SelectMany(component => component.Readings
            .Where(r => r.Model is not null && r.Status is not null
                && r.Reason is not (UnknownReason.NotSupported or UnknownReason.NoReader))
            .GroupBy(r => r.StableId ?? r.Model)
            .Select(g => new Unit(
                agent, component.Name, g.First().Model, g.Select(r => r.Firmware).FirstOrDefault(f => f is not null),
                g.Select(r => r.Status!.Value).MaxBy(Severity))));

    private static int Severity(HealthStatus status) => status switch
    {
        HealthStatus.Critical => 3,
        HealthStatus.Warning => 2,
        HealthStatus.Unknown => 1,
        _ => 0,
    };

    private static string Text(string[] columns, List<object[]> rows)
    {
        var cells = rows.Select(r => r.Select(c => Convert.ToString(c, CultureInfo.InvariantCulture) ?? "").ToArray()).ToList();
        var widths = columns.Select((c, i) => Math.Max(c.Length, cells.Select(r => r[i].Length).DefaultIfEmpty(0).Max())).ToArray();
        var text = new StringBuilder();
        foreach (var line in cells.Prepend(columns))
            text.AppendLine(string.Join("  ", line.Select((c, i) => c.PadRight(widths[i]))).TrimEnd());
        return text.ToString();
    }

    private static string Csv(string[] columns, List<object[]> rows)
    {
        static string Field(object value)
        {
            var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            return text.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? $"\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : text;
        }

        var csv = new StringBuilder();
        foreach (var row in rows.Prepend(columns.Cast<object>().ToArray()))
            csv.Append(string.Join(',', row.Select(Field))).Append('\n');
        return csv.ToString();
    }

    private static string Json(string[] columns, List<object[]> rows) => JsonSerializer.Serialize(
        rows.Select(r => columns.Zip(r).ToDictionary(p => p.First, p => p.Second)),
        new JsonSerializerOptions { WriteIndented = true });
}
