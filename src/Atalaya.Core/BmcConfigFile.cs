using System.Text.Json;
using System.Text.Json.Nodes;

namespace Atalaya.Core;

/// <summary>
/// Guarda o quita el BMC o la consola central en la configuración sin cambiar nada más. Nunca guarda credenciales
/// ni tokens.
/// </summary>
public static class BmcConfigFile
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <param name="systemMetrics">Umbrales obligatorios del sistema; null para Windows.</param>
    /// <returns>Null si se guardó; si no, el motivo, y el archivo no cambia.</returns>
    public static string? Update(string configPath, BmcSettings? bmc, IReadOnlyList<string>? systemMetrics) =>
        Update(configPath, "bmc", bmc is null ? null : Endpoint(bmc.Url, bmc.CertificateSha256, bmc.IntervalSeconds), systemMetrics);

    /// <inheritdoc cref="Update(string, BmcSettings?, IReadOnlyList{string}?)"/>
    public static string? UpdateConsole(string configPath, ConsoleSettings? console, IReadOnlyList<string>? systemMetrics) =>
        Update(
            configPath, "console",
            console is null ? null : Endpoint(console.Url, console.CertificateSha256, console.IntervalSeconds), systemMetrics);

    private static JsonObject Endpoint(string url, string fingerprint, int interval) => new()
    {
        ["url"] = url,
        ["certificateSha256"] = fingerprint,
        ["intervalSeconds"] = interval,
    };

    private static string? Update(string configPath, string key, JsonObject? value, IReadOnlyList<string>? systemMetrics)
    {
        try
        {
            var json = JsonNode.Parse(File.ReadAllText(configPath))?.AsObject()
                ?? throw new InvalidDataException("La configuración está vacía.");
            if (value is null)
                json.Remove(key);
            else
                json[key] = value;

            var text = json.ToJsonString(Indented);
            // Se comprueba la configuración completa antes de guardarla, para no dejar al servicio sin arrancar.
            AtalayaConfig.Parse(text, systemMetrics);
            ReportFile.Write(configPath, text);
            return null;
        }
        catch (Exception e) when (e is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
    }
}
