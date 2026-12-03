using System.Globalization;
using System.Text;

namespace Atalaya.Core;

/// <summary>
/// Estado en el formato de texto de Prometheus, para el lector «textfile» de node_exporter y windows_exporter
/// (RNF-LOG-04). Sin IDs ni modelos de hardware, que no salen del equipo, y sin marcas de tiempo, que ese lector no
/// admite.
/// </summary>
public static class PrometheusText
{
    private const string Codes = "0 OK, 1 Warning, 2 Critical, 3 Unknown (RG-01)";

    public static string Format(MachineSnapshot snapshot)
    {
        var text = new StringBuilder();
        Gauge(text, "atalaya_machine_status", $"Estado del equipo: {Codes}.");
        text.Append($"atalaya_machine_status {(int)snapshot.Status}\n");

        Gauge(text, "atalaya_component_status", $"Estado de cada componente: {Codes}.");
        foreach (var component in snapshot.Components.Where(c => c.Status is not null))
            text.Append($"atalaya_component_status{{component=\"{Escape(component.Name)}\"}} {(int)component.Status!}\n");

        Gauge(text, "atalaya_reading_status", $"Peor estado de cada métrica en su componente: {Codes}.");
        foreach (var component in snapshot.Components)
        {
            // Los datos informativos y las limitaciones conocidas no deben avisar a nadie.
            var worst = component.Readings
                .Where(r => r.Status is { } status && !IsKnownLimitation(r))
                .GroupBy(r => r.Metric)
                .Select(g => (Metric: g.Key, Status: g.Max(r => Severity(r.Status!.Value))));
            foreach (var (metric, severity) in worst)
            {
                text.Append(
                    $"atalaya_reading_status{{component=\"{Escape(component.Name)}\",metric=\"{Escape(metric)}\"}} {(int)FromSeverity(severity)}\n");
            }
        }

        Gauge(text, "atalaya_coverage_read", "Indicadores leídos (RG-05).");
        text.Append($"atalaya_coverage_read {snapshot.Read}\n");
        Gauge(text, "atalaya_coverage_expected", "Indicadores esperados (RG-05).");
        text.Append($"atalaya_coverage_expected {snapshot.Expected}\n");
        Gauge(text, "atalaya_last_update_timestamp_seconds", "Fecha de los datos, para detectar que Atalaya dejó de informar.");
        text.Append(string.Create(
            CultureInfo.InvariantCulture, $"atalaya_last_update_timestamp_seconds {snapshot.Timestamp.ToUnixTimeSeconds()}\n"));
        Gauge(text, "atalaya_info", "Versión de Atalaya.");
        text.Append($"atalaya_info{{version=\"{Escape(snapshot.CollectorVersion)}\"}} 1\n");
        return text.ToString();
    }

    private static void Gauge(StringBuilder text, string name, string help) =>
        text.Append($"# HELP {name} {help}\n# TYPE {name} gauge\n");

    private static bool IsKnownLimitation(SnapshotReading reading) =>
        reading.Reason is UnknownReason.NotSupported or UnknownReason.NoReader;

    // Los códigos no indican gravedad: el orden es Critical > Warning > Unknown > OK, como en el rollup.
    private static int Severity(HealthStatus status) => status switch
    {
        HealthStatus.Critical => 3,
        HealthStatus.Warning => 2,
        HealthStatus.Unknown => 1,
        _ => 0,
    };

    private static HealthStatus FromSeverity(int severity) => severity switch
    {
        3 => HealthStatus.Critical,
        2 => HealthStatus.Warning,
        1 => HealthStatus.Unknown,
        _ => HealthStatus.Ok,
    };

    /// <summary>Escape de los valores de las etiquetas, según el formato de texto de Prometheus.</summary>
    private static string Escape(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);
}
