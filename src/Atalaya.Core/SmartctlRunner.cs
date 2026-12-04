using System.Text.Json;
using System.Text.RegularExpressions;

namespace Atalaya.Core;

public sealed record SmartctlDevice(string Name, string Type);

public enum SmartctlOutcome
{
    Read,
    Standby,
    Failed,
}

/// <param name="Json">Salida de smartctl; solo tiene valor si el resultado es Read.</param>
public sealed record SmartctlResult(SmartctlDevice Device, SmartctlOutcome Outcome, string? Json);

/// <summary>Ejecuta smartctl solo para leer, con argumentos fijos y dispositivos validados.</summary>
public static partial class SmartctlRunner
{
    private const int StandbyExitCode = 3;
    private const int CommandOrOpenFailed = 0b11;

    /// <summary>Lee todos los discos detectados. Devuelve null si falla la detección.</summary>
    /// <param name="detectSata">Solo en Linux: ver <see cref="ReadArguments"/>.</param>
    public static async Task<IReadOnlyList<SmartctlResult>?> ReadAllAsync(
        string smartctlPath, TimeSpan timeoutPerDevice, CancellationToken cancellationToken = default,
        bool detectSata = false)
    {
        var scan = await ProcessRunner.RunAsync(
            smartctlPath, ["--scan", "-j"], timeoutPerDevice, cancellationToken: cancellationToken);
        if (scan is not { ExitCode: 0 } || ParseScan(scan.Output) is not { } devices)
            return null;

        var results = new List<SmartctlResult>();
        foreach (var device in devices)
        {
            var result = await ProcessRunner.RunAsync(
                smartctlPath, ReadArguments(device, detectSata), timeoutPerDevice, cancellationToken: cancellationToken);
            var outcome = Classify(result);
            results.Add(new(device, outcome, outcome == SmartctlOutcome.Read ? result!.Output : null));
        }

        return results;
    }

    /// <summary>Devuelve null si la lista no es válida. Una lista vacía es una lectura válida.</summary>
    public static IReadOnlyList<SmartctlDevice>? ParseScan(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("devices", out var list)
                || list.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var devices = new List<SmartctlDevice>();
            foreach (var item in list.EnumerateArray())
            {
                // Descartar solo el dispositivo no válido dejaría un disco sin vigilar.
                if (Text(item, "name") is not { } name || !DeviceName().IsMatch(name)
                    || Text(item, "type") is not { } type || !DeviceType().IsMatch(type))
                {
                    return null;
                }

                devices.Add(new(name, type));
            }

            return devices;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Se indica -d porque la detección automática del tipo podría despertar el disco. El código 3 distingue
    /// un disco en reposo de uno que no se pudo abrir (2). En Linux, la búsqueda muestra los discos SATA como «scsi»;
    /// con «sat,auto», smartctl usa SATA solo si la consulta INQUIRY, que Linux responde sin acceder al disco, indica
    /// que es ATA.
    /// </summary>
    public static IReadOnlyList<string> ReadArguments(SmartctlDevice device, bool detectSata = false) =>
        ["-j", "-a", "-n", $"standby,{StandbyExitCode}", "-d", TypeArgument(device, detectSata), device.Name];

    /// <summary>Tipo que se pasa con -d. Ver <see cref="ReadArguments"/>.</summary>
    public static string TypeArgument(SmartctlDevice device, bool detectSata) =>
        detectSata && device.Type == "scsi" ? "sat,auto" : device.Type;

    /// <summary>El código de salida es una máscara de bits: solo los dos primeros impiden usar el resultado.</summary>
    public static SmartctlOutcome Classify(ProcessResult? result) => result switch
    {
        null => SmartctlOutcome.Failed,
        // El 3 también puede ser la suma de dos errores (1 + 2), por eso se exige el mensaje de reposo.
        { ExitCode: StandbyExitCode } when ReportsStandby(result.Output) => SmartctlOutcome.Standby,
        { ExitCode: < 0 } => SmartctlOutcome.Failed,
        _ when (result.ExitCode & CommandOrOpenFailed) != 0 => SmartctlOutcome.Failed,
        _ when string.IsNullOrWhiteSpace(result.Output) => SmartctlOutcome.Failed,
        _ => SmartctlOutcome.Read,
    };

    private static bool ReportsStandby(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("smartctl", out var smartctl)
                && smartctl.ValueKind == JsonValueKind.Object
                && smartctl.TryGetProperty("messages", out var messages)
                && messages.ValueKind == JsonValueKind.Array
                && messages.EnumerateArray().Any(
                    m => Text(m, "string") is { } text && StandbyMessage().IsMatch(text));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string? Text(JsonElement item, string property) =>
        item.ValueKind == JsonValueKind.Object
        && item.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    [GeneratedRegex(@"\ADevice is in (STANDBY|SLEEP)\b")]
    private static partial Regex StandbyMessage();

    [GeneratedRegex(@"\A/dev/[A-Za-z0-9_,]+\z")]
    private static partial Regex DeviceName();

    [GeneratedRegex(@"\A[a-z0-9][A-Za-z0-9_,+/]*\z")]
    private static partial Regex DeviceType();
}
