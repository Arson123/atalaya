using System.Text.Json;

namespace Atalaya.Core.Active;

/// <summary>Ejecuta smartctl con estos argumentos. Null si no se pudo ejecutar o agotó su tiempo.</summary>
public delegate Task<ProcessResult?> SmartctlCall(IReadOnlyList<string> arguments, CancellationToken cancellationToken);

/// <summary>
/// Autotests SMART corto y largo (HU-039, RF-ACT-04). El disco solo lee su superficie: no modifica datos. Solo se usan
/// discos de smartctl --scan y argumentos fijos. Campos JSON comprobados en el código de smartmontools 7.4 y 7.5.
/// </summary>
public sealed class SmartSelfTest
{
    public const string ShortId = "smart.short";
    public const string LongId = "smart.long";

    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    // Margen ante discos que tardan más de lo que anuncian: el doble más 5 minutos.
    private static readonly TimeSpan ExtraTime = TimeSpan.FromMinutes(5);

    // smartctl no publica la duración del autotest extendido de NVMe; el corto dura como mucho 2 minutos (NVMe 1.4).
    private static readonly TimeSpan NvmeShort = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan NvmeLong = TimeSpan.FromMinutes(120);
    private static readonly TimeSpan AtaShortFallback = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan AtaLongFallback = TimeSpan.FromMinutes(120);

    private readonly SmartctlCall _smartctl;
    private readonly bool _detectSata;
    private readonly Func<TimeSpan, CancellationToken, Task> _wait;

    /// <param name="detectSata">Solo en Linux: ver <see cref="SmartctlRunner.ReadArguments"/>.</param>
    /// <param name="wait">Espera entre consultas del avance; las pruebas la sustituyen.</param>
    public SmartSelfTest(SmartctlCall smartctl, bool detectSata = false, Func<TimeSpan, CancellationToken, Task>? wait = null)
    {
        _smartctl = smartctl;
        _detectSata = detectSata;
        _wait = wait ?? Task.Delay;
        Definitions =
        [
            Definition(ShortId, extended: false, "Autotest SMART corto: cada disco revisa sus componentes y parte de su superficie.", TimeSpan.FromMinutes(10)),
            Definition(LongId, extended: true, "Autotest SMART largo: cada disco lee toda su superficie.", TimeSpan.FromHours(2)),
        ];
    }

    public IReadOnlyList<ActiveTestDefinition> Definitions { get; }

    public static SmartctlCall Runner(string smartctlPath) =>
        (arguments, cancellationToken) => ProcessRunner.RunAsync(
            smartctlPath, arguments, TimeSpan.FromMinutes(1), cancellationToken: cancellationToken);

    private enum DiskOutcome
    {
        Passed,
        Failed,
        Unsupported,
        Error,
    }

    private ActiveTestDefinition Definition(string id, bool extended, string description, TimeSpan nominal) =>
        new(
            id, description, nominal,
            "Despierta los discos y baja su rendimiento mientras dura.",
            "Bajo: el disco solo lee, no cambia datos. Se puede detener en cualquier momento.",
            ModifiesData: false,
            (target, ct) => RunAsync(extended, target, ct),
            CancelAsync,
            (target, ct) => EstimateAsync(extended, target, ct));

    private async Task<ActiveTestResult> RunAsync(bool extended, string? target, CancellationToken cancellationToken)
    {
        var disks = await DisksAsync(target, cancellationToken)
            ?? throw new IOException("no se pudo obtener la lista de discos (smartctl --scan)");
        if (disks.Count == 0)
        {
            throw target is null
                ? new IOException("smartctl no encontró ningún disco")
                : new ArgumentException($"{target} no está en la lista de discos de smartctl --scan");
        }

        var states = new List<DiskState>();
        foreach (var device in disks)
        {
            var state = new DiskState(device, TypeOf(device));
            states.Add(state);
            var status = await StatusAsync(state, extended, cancellationToken);
            state.Model = status?.Model;
            if (status is null)
                state.Finish(DiskOutcome.Error, "no se pudo leer su estado");
            else if (!status.Supported)
                state.Finish(DiskOutcome.Unsupported, "no admite autotests");
            else if (status.Running)
                state.Finish(DiskOutcome.Error, "ya tenía un autotest en curso; no se inició otro");
            else if (await _smartctl(["-j", "-t", extended ? "long" : "short", "-d", state.Type, device.Name], cancellationToken)
                     is not { ExitCode: var code } || (code & 0b111) != 0)
                state.Finish(DiskOutcome.Error, "no se pudo iniciar el autotest");
            else
                state.MaxPolls = (int)Math.Ceiling((2 * status.Estimate + ExtraTime) / PollInterval);
        }

        var polls = 0;
        while (states.Any(s => s.Outcome is null))
        {
            await _wait(PollInterval, cancellationToken);
            polls++;
            foreach (var state in states.Where(s => s.Outcome is null))
            {
                // Un estado ilegible se vuelve a consultar; el límite de tiempo evita esperar para siempre.
                if (await StatusAsync(state, extended, cancellationToken) is { Supported: true, Running: false } status)
                {
                    state.Finish(status.Outcome, status.Text);
                }
                else if (polls >= state.MaxPolls)
                {
                    await _smartctl(["-j", "-X", "-d", state.Type, state.Device.Name], cancellationToken);
                    state.Finish(DiskOutcome.Error, "superó el tiempo previsto y se detuvo");
                }
            }
        }

        var detail = string.Join("; ", states.Select(s => s.Summary));
        if (states.Any(s => s.Outcome == DiskOutcome.Failed))
            return new(false, detail);
        if (states.All(s => s.Outcome == DiskOutcome.Unsupported))
            throw new IOException($"ningún disco admite autotests SMART: {detail}");
        if (states.Any(s => s.Outcome == DiskOutcome.Error))
            throw new IOException(detail);
        return new(true, detail);
    }

    /// <summary>Detiene el autotest con -X. Con -n standby no despierta los discos en reposo, que no tienen ninguno.</summary>
    private async Task CancelAsync(string? target, CancellationToken cancellationToken)
    {
        foreach (var device in await DisksAsync(target, cancellationToken) ?? [])
            await _smartctl(["-j", "-n", "standby,3", "-X", "-d", TypeOf(device), device.Name], cancellationToken);
    }

    /// <summary>La duración del disco más lento, o null si ningún disco admite autotests.</summary>
    private async Task<TimeSpan?> EstimateAsync(bool extended, string? target, CancellationToken cancellationToken)
    {
        TimeSpan? slowest = null;
        foreach (var device in await DisksAsync(target, cancellationToken) ?? [])
        {
            if (await StatusAsync(new DiskState(device, TypeOf(device)), extended, cancellationToken) is { Supported: true } status
                && (slowest is null || status.Estimate > slowest))
                slowest = status.Estimate;
        }

        return slowest;
    }

    /// <summary>Solo discos de smartctl --scan: ningún otro nombre llega a smartctl. Null si falla la lista.</summary>
    private async Task<IReadOnlyList<SmartctlDevice>?> DisksAsync(string? target, CancellationToken cancellationToken)
    {
        var scan = await _smartctl(["--scan", "-j"], cancellationToken);
        if (scan is not { ExitCode: 0 } || SmartctlRunner.ParseScan(scan.Output) is not { } devices)
            return null;
        return target is null ? devices : [.. devices.Where(d => d.Name == target)];
    }

    private string TypeOf(SmartctlDevice device) => SmartctlRunner.TypeArgument(device, _detectSata);

    private async Task<Status?> StatusAsync(DiskState disk, bool extended, CancellationToken cancellationToken)
    {
        // -i da el modelo; -c, el estado del autotest y su duración en ATA; -l selftest, el registro de NVMe.
        var result = await _smartctl(
            ["-j", "-i", "-c", "-l", "selftest", "-d", disk.Type, disk.Device.Name], cancellationToken);
        return SmartctlRunner.Classify(result) == SmartctlOutcome.Read ? Parse(result!.Output, extended) : null;
    }

    private sealed record Status(bool Supported, string? Model, TimeSpan Estimate, bool Running, DiskOutcome Outcome, string Text);

    private static Status? Parse(string json, bool extended)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var model = Text(Get(root, "model_name"));

            if (Get(root, "ata_smart_data") is { } ata)
            {
                var status = Get(ata, "self_test", "status");
                var estimate = Number(Get(ata, "self_test", "polling_minutes", extended ? "extended" : "short")) is > 0 and var m
                    ? TimeSpan.FromMinutes(m)
                    : extended ? AtaLongFallback : AtaShortFallback;
                var text = Text(Get(status, "string")) ?? "sin resultado";
                return new(
                    Get(ata, "capabilities", "self_tests_supported")?.ValueKind == JsonValueKind.True,
                    model,
                    estimate,
                    Number(Get(status, "value")) >> 4 == 0xF,
                    // smartctl solo da «passed» si el autotest terminó: no lo da si se interrumpió.
                    Get(status, "passed")?.ValueKind switch
                    {
                        JsonValueKind.True => DiskOutcome.Passed,
                        JsonValueKind.False => DiskOutcome.Failed,
                        _ => DiskOutcome.Error,
                    },
                    text);
            }

            if (Get(root, "nvme_self_test_log") is { } log)
            {
                // smartctl omite las entradas vacías; la primera es el autotest más reciente.
                var last = Get(log, "table") is { ValueKind: JsonValueKind.Array } table
                    ? table.EnumerateArray().FirstOrDefault(e => e.ValueKind == JsonValueKind.Object)
                    : default;
                var code = Number(Get(last, "self_test_code", "value"));
                var result = Number(Get(last, "self_test_result", "value"));
                var (outcome, text) = code != (extended ? 2 : 1)
                    ? (DiskOutcome.Error, "el registro del disco no muestra el resultado")
                    : result switch
                    {
                        0 => (DiskOutcome.Passed, "correcto"),
                        6 or 7 => (DiskOutcome.Failed, Text(Get(last, "self_test_result", "string")) ?? "con errores"),
                        _ => (DiskOutcome.Error, Text(Get(last, "self_test_result", "string")) ?? "sin resultado"),
                    };
                return new(
                    true, model, extended ? NvmeLong : NvmeShort,
                    Number(Get(log, "current_self_test_operation", "value")) is not (0 or null), outcome, text);
            }

            // Sin estos datos, el disco (o su adaptador USB o RAID) no admite autotests.
            return new(false, model, TimeSpan.Zero, false, DiskOutcome.Unsupported, "no admite autotests");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement? Get(JsonElement? element, params string[] path)
    {
        foreach (var name in path)
        {
            if (element is not { ValueKind: JsonValueKind.Object } e || !e.TryGetProperty(name, out var next))
                return null;
            element = next;
        }

        return element;
    }

    private static string? Text(JsonElement? element) =>
        element?.ValueKind == JsonValueKind.String ? element.Value.GetString() : null;

    private static int? Number(JsonElement? element) =>
        element?.ValueKind == JsonValueKind.Number && element.Value.TryGetInt32(out var value) ? value : null;

    private sealed class DiskState(SmartctlDevice device, string type)
    {
        public SmartctlDevice Device { get; } = device;

        public string Type { get; } = type;

        public string? Model { get; set; }

        public int MaxPolls { get; set; }

        public DiskOutcome? Outcome { get; private set; }

        private string _text = "";

        public void Finish(DiskOutcome outcome, string text) => (Outcome, _text) = (outcome, text);

        /// <summary>Nombre, modelo y resultado; nunca el número de serie.</summary>
        public string Summary => $"{Device.Name} ({Model ?? "modelo desconocido"}): " + Outcome switch
        {
            DiskOutcome.Passed => "correcto",
            DiskOutcome.Failed => $"con errores ({_text})",
            DiskOutcome.Unsupported => "no admite autotests",
            _ => $"error: {_text}",
        };
    }
}
