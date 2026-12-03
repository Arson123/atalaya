using System.Text.Json;
using System.Text.Json.Nodes;

namespace Atalaya.Core;

/// <summary>Guarda o quita el BMC en la configuración sin cambiar nada más. Nunca guarda la credencial.</summary>
public static class BmcConfigFile
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <param name="systemMetrics">Umbrales obligatorios del sistema; null para Windows.</param>
    /// <returns>Null si se guardó; si no, el motivo, y el archivo no cambia.</returns>
    public static string? Update(string configPath, BmcSettings? bmc, IReadOnlyList<string>? systemMetrics)
    {
        try
        {
            var json = JsonNode.Parse(File.ReadAllText(configPath))?.AsObject()
                ?? throw new InvalidDataException("La configuración está vacía.");
            if (bmc is null)
            {
                json.Remove("bmc");
            }
            else
            {
                json["bmc"] = new JsonObject
                {
                    ["url"] = bmc.Url,
                    ["certificateSha256"] = bmc.CertificateSha256,
                    ["intervalSeconds"] = bmc.IntervalSeconds,
                };
            }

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
