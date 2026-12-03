using System.Text.Json;

namespace Atalaya.Core.Redfish;

public enum RedfishKind
{
    System,
    Chassis,
    Processor,
    Memory,
    Drive,
    PowerSupply,
    Fan,
    Sensor,
}

/// <param name="Path">Ruta Redfish del recurso, o la del elemento dentro de otro recurso (con «#»).</param>
/// <param name="StableId">Modelo:serie en los discos, para unirlos a SMART; «redfish:» y la ruta en el resto.</param>
public sealed record RedfishResource(
    RedfishKind Kind,
    string Path,
    string StableId,
    string? Model,
    string Name,
    string? State,
    string? Health,
    string? HealthRollup,
    string? Firmware = null);

public sealed record RedfishLogEntry(DateTimeOffset? Created, string? Severity);

/// <param name="Error">Error que impidió leer el BMC, sin la credencial; null si se pudo leer.</param>
/// <param name="Complete">False si algún recurso no respondió o se alcanzó un límite.</param>
/// <param name="LogTruncated">True si el registro tenía más entradas de las que se revisan.</param>
public sealed record RedfishWalk(
    string? Error,
    bool Complete,
    bool LogTruncated,
    IReadOnlyList<RedfishResource> Resources,
    IReadOnlyList<RedfishLogEntry> Log);

/// <summary>
/// Recorre el BMC desde /redfish/v1 (RF-SRV-01 y 02). Solo sigue enlaces de Redfish del mismo BMC, cada uno una
/// vez, y se detiene en los límites.
/// </summary>
public sealed class RedfishWalker
{
    public const int MaxResources = 2000;
    public const int MaxLogEntries = 1000;
    private const int MaxRequests = 4000;
    private const string Root = "/redfish/v1";

    private readonly Func<string, CancellationToken, Task<RedfishResponse>> _get;
    private readonly CancellationToken _cancellationToken;
    private readonly HashSet<string> _visited = [];
    private readonly List<RedfishResource> _resources = [];
    private readonly List<RedfishLogEntry> _log = [];
    private bool _complete = true;
    private bool _logTruncated;

    private RedfishWalker(Func<string, CancellationToken, Task<RedfishResponse>> get, CancellationToken cancellationToken)
    {
        _get = get;
        _cancellationToken = cancellationToken;
    }

    public static async Task<RedfishWalk> WalkAsync(
        Func<string, CancellationToken, Task<RedfishResponse>> get, CancellationToken cancellationToken)
    {
        var walker = new RedfishWalker(get, cancellationToken);
        var root = await get(Root, cancellationToken);
        if (root.Json is null)
            return new(root.Error ?? "respuesta no válida", false, false, [], []);

        walker._visited.Add(Root);
        using (root.Json)
        {
            var service = root.Json.RootElement;
            await walker.ForEachMemberAsync(Link(service, "Systems"), walker.ReadSystemAsync);
            await walker.ForEachMemberAsync(Link(service, "Chassis"), walker.ReadChassisAsync);
            await walker.ForEachMemberAsync(Link(service, "Managers"), walker.ReadManagerAsync);
        }

        return new(null, walker._complete, walker._logTruncated, walker._resources, walker._log);
    }

    private async Task ReadSystemAsync(JsonElement system, string path)
    {
        Add(RedfishKind.System, system, path);
        await ForEachMemberAsync(Link(system, "Processors"), (item, itemPath) => Task.FromResult(Add(RedfishKind.Processor, item, itemPath)));
        await ForEachMemberAsync(Link(system, "Memory"), (item, itemPath) => Task.FromResult(Add(RedfishKind.Memory, item, itemPath)));
        await ForEachMemberAsync(Link(system, "Storage"), async (storage, _) =>
        {
            foreach (var drive in Links(storage, "Drives"))
                await ReadAsync(drive, (item, itemPath) => Task.FromResult(Add(RedfishKind.Drive, item, itemPath)));
        });
    }

    private async Task ReadChassisAsync(JsonElement chassis, string path)
    {
        Add(RedfishKind.Chassis, chassis, path);

        // PowerSubsystem y ThermalSubsystem sustituyen a Power y Thermal, que muchos BMC siguen usando.
        if (Link(chassis, "PowerSubsystem") is { } power)
        {
            await ReadAsync(power, async (subsystem, _) => await ForEachMemberAsync(
                Link(subsystem, "PowerSupplies"), (item, itemPath) => Task.FromResult(Add(RedfishKind.PowerSupply, item, itemPath))));
        }
        else if (Link(chassis, "Power") is { } oldPower)
        {
            await ReadAsync(oldPower, (doc, _) => Task.FromResult(AddInline(RedfishKind.PowerSupply, doc, "PowerSupplies")));
        }

        if (Link(chassis, "ThermalSubsystem") is { } thermal)
        {
            await ReadAsync(thermal, async (subsystem, _) => await ForEachMemberAsync(
                Link(subsystem, "Fans"), (item, itemPath) => Task.FromResult(Add(RedfishKind.Fan, item, itemPath))));
        }
        else if (Link(chassis, "Thermal") is { } oldThermal)
        {
            await ReadAsync(oldThermal, (doc, _) =>
            {
                AddInline(RedfishKind.Fan, doc, "Fans");
                AddInline(RedfishKind.Sensor, doc, "Temperatures");
                return Task.CompletedTask;
            });
        }

        await ForEachMemberAsync(Link(chassis, "Sensors"), (item, itemPath) => Task.FromResult(Add(RedfishKind.Sensor, item, itemPath)));
    }

    private Task ReadManagerAsync(JsonElement manager, string path) =>
        ForEachMemberAsync(Link(manager, "LogServices"), async (service, _) =>
        {
            var entries = Link(service, "Entries");
            // Las entradas vienen dentro de la colección, con sus páginas.
            while (entries is not null && !_logTruncated)
            {
                var next = (string?)null;
                await ReadAsync(entries, (collection, _) =>
                {
                    foreach (var entry in Array(collection, "Members"))
                    {
                        if (_log.Count >= MaxLogEntries)
                        {
                            _logTruncated = true;
                            break;
                        }

                        _log.Add(new(Date(entry, "Created"), Text(entry, "Severity")));
                    }

                    next = Text(collection, "Members@odata.nextLink");
                    return Task.CompletedTask;
                });
                entries = next;
            }
        });

    /// <summary>Lee una colección, con sus páginas, y cada uno de sus miembros.</summary>
    private async Task ForEachMemberAsync(string? collection, Func<JsonElement, string, Task> read)
    {
        while (collection is not null)
        {
            var members = new List<string>();
            string? next = null;
            await ReadAsync(collection, (doc, _) =>
            {
                members.AddRange(Links(doc, "Members"));
                next = Text(doc, "Members@odata.nextLink");
                return Task.CompletedTask;
            });

            foreach (var member in members)
                await ReadAsync(member, read);
            collection = next;
        }
    }

    private async Task ReadAsync(string path, Func<JsonElement, string, Task> read)
    {
        // Solo rutas de Redfish de este BMC, cada una una vez: evita bucles y enlaces a otros sitios.
        if (!path.StartsWith(Root + "/", StringComparison.Ordinal) || !_visited.Add(path))
            return;
        if (_resources.Count >= MaxResources || _visited.Count > MaxRequests)
        {
            _complete = false;
            return;
        }

        var response = await _get(path, _cancellationToken);
        if (response.Json is null)
        {
            _complete = false;
            return;
        }

        using (response.Json)
            await read(response.Json.RootElement, path);
    }

    private bool Add(RedfishKind kind, JsonElement item, string path)
    {
        if (_resources.Count >= MaxResources)
        {
            _complete = false;
            return false;
        }

        var status = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("Status", out var s) ? s : default;
        var model = Text(item, "Model")?.Trim();
        var serial = Text(item, "SerialNumber")?.Trim();
        var id = kind == RedfishKind.Drive && !string.IsNullOrEmpty(model) && !string.IsNullOrEmpty(serial)
            ? $"{model}:{serial}"
            : $"redfish:{path}";
        _resources.Add(new(
            kind, path, id, string.IsNullOrEmpty(model) ? null : model,
            Text(item, "Name") ?? Text(item, "Id") ?? path,
            Text(status, "State"), Text(status, "Health"), Text(status, "HealthRollup"), Text(item, "FirmwareVersion")));
        return true;
    }

    /// <summary>Elementos dentro de Power o Thermal, que no tienen una ruta propia.</summary>
    private bool AddInline(RedfishKind kind, JsonElement doc, string property)
    {
        var index = 0;
        foreach (var item in Array(doc, property))
        {
            var path = Text(item, "@odata.id") ?? $"{property}#{index}";
            index++;
            if (!Add(kind, item, path))
                return false;
        }

        return true;
    }

    private static string? Link(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var link)
            ? Text(link, "@odata.id")
            : null;

    private static IEnumerable<string> Links(JsonElement element, string property) =>
        Array(element, property).Select(item => Text(item, "@odata.id")).OfType<string>();

    private static IEnumerable<JsonElement> Array(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var array)
        && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().ToList()
            : [];

    private static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static DateTimeOffset? Date(JsonElement element, string property) =>
        Text(element, property) is { } text
        && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var date)
            ? date
            : null;
}
