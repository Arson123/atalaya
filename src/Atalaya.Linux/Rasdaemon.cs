using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Atalaya.Core;

namespace Atalaya.Linux;

/// <summary>
/// Lee los errores Machine Check que rasdaemon escribe en el registro del sistema. No lee su base de datos, porque
/// bloquearla puede hacer que pierda errores.
/// </summary>
// shortcut: depende del texto que escriben las versiones 0.8.0 a 1.0.1 de rasdaemon; si cambia, sale en Unknown.
public static partial class Rasdaemon
{
    private const string Unit = "rasdaemon.service";
    private const ulong Valid = 1UL << 63;
    private const ulong Uncorrected = 1UL << 61;

    // Solo en AMD y Hygon: error no corregido que aún no se ha usado.
    private const ulong Deferred = 1UL << 44;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public static async Task<RasdaemonInput> ReadAsync(CancellationToken cancellationToken)
    {
        var state = await ProcessRunner.RunAsync(
            "/usr/bin/systemctl", ["show", Unit, "--property=ActiveState", "--property=InvocationID"], Timeout,
            10_000, cancellationToken);
        var journal = await ProcessRunner.RunAsync(
            "/usr/bin/journalctl",
            [
                "--output=json", "--all", "--no-pager", "--quiet", "--since=-90d", "--lines=2000",
                "--output-fields=MESSAGE,_SYSTEMD_UNIT,_UID,_TRANSPORT,_SYSTEMD_INVOCATION_ID",
                $"_SYSTEMD_UNIT={Unit}",
            ],
            Timeout, cancellationToken: cancellationToken);
        return Parse(state is { ExitCode: 0 } ? state.Output : null, journal is { ExitCode: 0 } ? journal.Output : null);
    }

    /// <param name="unitState">Salida de systemctl show, o null si falló.</param>
    /// <param name="journal">Salida JSON de journalctl, o null si falló.</param>
    internal static RasdaemonInput Parse(string? unitState, string? journal)
    {
        var properties = (unitState ?? "").Split('\n')
            .Select(line => line.Trim().Split('=', 2))
            .Where(parts => parts.Length == 2)
            .ToDictionary(parts => parts[0], parts => parts[1]);
        var invocation = properties.GetValueOrDefault("ActiveState") == "active"
            && properties.GetValueOrDefault("InvocationID") is { Length: > 0 } id
                ? id
                : null;
        if (journal is null)
            return new(invocation, null, null);

        var events = new List<MachineCheckEvent>();
        var (listening, failed) = (false, false);
        foreach (var line in journal.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (ParseEntry(line) is not { } entry)
                return new(invocation, null, null);
            // Los campos que empiezan por «_» los añade el sistema y los programas no los pueden cambiar.
            if (entry.Unit != Unit || entry.Uid != "0")
                continue;

            if (entry.Invocation == invocation && invocation is not null)
            {
                listening |= entry.Message.Contains("Listening to events", StringComparison.Ordinal);
                failed |= entry.Message.Contains("Can't get traces from mce:mce_record", StringComparison.Ordinal)
                    || entry.Message.Contains("Can't register mce handler", StringComparison.Ordinal);
            }

            if (entry.Transport == "stdout" && McePrefix().IsMatch(entry.Message))
                events.Add(new(entry.Time, Classify(entry.Message)));
        }

        return new(invocation, failed ? false : listening ? true : null, events);
    }

    private sealed record Entry(
        DateTimeOffset Time, string Message, string? Unit, string? Uid, string? Transport, string? Invocation);

    /// <summary>Devuelve null si la línea no es válida o falta un dato necesario.</summary>
    private static Entry? ParseEntry(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || Text(root, "__REALTIME_TIMESTAMP") is not { } stamp
                || !long.TryParse(stamp, NumberStyles.None, CultureInfo.InvariantCulture, out var microseconds)
                || microseconds > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds() * 1000
                || Text(root, "MESSAGE") is not { } message)
            {
                return null;
            }

            return new(
                DateTimeOffset.UnixEpoch.AddTicks(microseconds * 10), message, Text(root, "_SYSTEMD_UNIT"),
                Text(root, "_UID"), Text(root, "_TRANSPORT"), Text(root, "_SYSTEMD_INVOCATION_ID"));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>journalctl escribe como lista de bytes los textos que no son UTF-8 válido.</summary>
    private static string? Text(JsonElement root, string name) =>
        !root.TryGetProperty(name, out var value) ? null
        : value.ValueKind == JsonValueKind.String ? value.GetString()
        : value.ValueKind == JsonValueKind.Array
            ? Encoding.UTF8.GetString([.. value.EnumerateArray().Select(b => b.GetByte())])
            : null;

    /// <summary>Usa el registro de estado del error, que es igual en todas las versiones.</summary>
    private static MachineCheckKind Classify(string message)
    {
        if (Status().Match(message) is not { Success: true } status
            || CpuType().Match(message) is not { Success: true } cpuType
            || !ulong.TryParse(status.Groups[1].Value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var bits)
            || (bits & Valid) == 0)
        {
            return MachineCheckKind.Unreadable;
        }

        var isAmd = cpuType.Groups[1].Value.StartsWith("AMD", StringComparison.Ordinal)
            || cpuType.Groups[1].Value.StartsWith("Hygon", StringComparison.Ordinal);
        return (bits & Uncorrected) != 0 || (isAmd && (bits & Deferred) != 0)
            ? MachineCheckKind.Uncorrected
            : MachineCheckKind.Corrected;
    }

    // Los eventos llevan delante el proceso y la CPU, por ejemplo «<idle>-0 [003]»; los avisos de rasdaemon, no.
    [GeneratedRegex(@"\[[0-9]{3,}\].*\smce_record:?\s")]
    private static partial Regex McePrefix();

    [GeneratedRegex("[ ,]status= ([0-9a-fA-F]{1,16})(?=,|$)")]
    private static partial Regex Status();

    [GeneratedRegex(", cpu_type= ([^,]+)")]
    private static partial Regex CpuType();
}

/// <summary>Avisa al momento de cada mensaje nuevo de rasdaemon. No interpreta su contenido.</summary>
public sealed class JournalWatcher : IDisposable
{
    private readonly Process _process;
    private volatile bool _disposed;

    private JournalWatcher(Process process) => _process = process;

    /// <summary>Devuelve null si no se puede iniciar. Si deja de funcionar, avisa con <paramref name="onFailure"/>.</summary>
    public static JournalWatcher? TryStart(Action onEntry, Action onFailure) => TryStart(
        "/usr/bin/journalctl",
        ["--follow", "--lines=0", "--quiet", "--output=cat", "_SYSTEMD_UNIT=rasdaemon.service"],
        onEntry, onFailure);

    internal static JournalWatcher? TryStart(
        string program, IReadOnlyList<string> arguments, Action onEntry, Action onFailure)
    {
        var process = new Process
        {
            StartInfo = new ProcessStartInfo(program, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
            },
        };
        var watcher = new JournalWatcher(process);
        process.OutputDataReceived += (_, e) =>
        {
            // Una línea nula indica que el programa terminó.
            if (watcher._disposed)
                return;
            if (e.Data is null)
                onFailure();
            else
                onEntry();
        };

        try
        {
            process.Start();
        }
        catch (Win32Exception)
        {
            process.Dispose();
            return null;
        }

        process.BeginOutputReadLine();
        return watcher;
    }

    public void Dispose()
    {
        _disposed = true;
        try
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            // El proceso ya terminó.
        }

        _process.Dispose();
    }
}
