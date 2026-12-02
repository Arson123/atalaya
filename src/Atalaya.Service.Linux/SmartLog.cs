using System.Text.Json;
using Atalaya.Core;

namespace Atalaya.Service.Linux;

/// <summary>Explica en el registro por qué no se pudo leer un disco, sin copiar su número de serie.</summary>
public static class SmartLog
{
    /// <summary>Null si el disco se leyó sin avisos.</summary>
    internal static string? Describe(SmartctlResult result)
    {
        var prefix = $"smartctl {result.Device.Name} ({result.Device.Type}): {result.Outcome}";
        if (result.Json is null)
            return result.Outcome == SmartctlOutcome.Read ? null : prefix;

        try
        {
            using var document = JsonDocument.Parse(result.Json);
            if (!document.RootElement.TryGetProperty("smartctl", out var smartctl) || smartctl.ValueKind != JsonValueKind.Object)
                return $"{prefix}, salida no válida";

            var code = smartctl.TryGetProperty("exit_status", out var status) && status.TryGetInt32(out var value) ? value : -1;
            // Solo los mensajes de smartctl, que describen el fallo; nunca los datos del disco.
            var messages = smartctl.TryGetProperty("messages", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray()
                    .Select(m => m.ValueKind == JsonValueKind.Object && m.TryGetProperty("string", out var text) ? text.GetString() : null)
                    .OfType<string>()
                    .ToList()
                : [];
            return code == 0 && messages.Count == 0 && result.Outcome == SmartctlOutcome.Read
                ? null
                : $"{prefix}, código {code}: {string.Join(" | ", messages)}".TrimEnd(' ', ':');
        }
        catch (JsonException)
        {
            return $"{prefix}, salida no válida";
        }
    }
}
