using System.Text.Json;
using Atalaya.Core.Redfish;

namespace Atalaya.Tests;

/// <summary>Datos de ejemplo propios, con la estructura del esquema Redfish (DSP0268).</summary>
public class RedfishWalkerTests
{
    private static string Link(string path) => $$"""{ "@odata.id": "{{path}}" }""";

    private static string Collection(params string[] members) =>
        $$"""{ "Members": [ {{string.Join(", ", members.Select(Link))}} ], "Members@odata.count": {{members.Length}} }""";

    private static string Item(string name, string health = "OK", string state = "Enabled", string extra = "") =>
        $$"""{ "Name": "{{name}}", "Status": { "State": "{{state}}", "Health": "{{health}}" }{{extra}} }""";

    /// <summary>Un servidor con un sistema, un chasis moderno y un BMC con registro.</summary>
    private static Dictionary<string, string> Server() => new()
    {
        ["/redfish/v1"] = """
            { "Systems": { "@odata.id": "/redfish/v1/Systems" }, "Chassis": { "@odata.id": "/redfish/v1/Chassis" },
              "Managers": { "@odata.id": "/redfish/v1/Managers" } }
            """,
        ["/redfish/v1/Systems"] = Collection("/redfish/v1/Systems/1"),
        ["/redfish/v1/Systems/1"] = """
            { "Name": "Servidor", "Status": { "State": "Enabled", "Health": "OK", "HealthRollup": "Warning" },
              "Processors": { "@odata.id": "/redfish/v1/Systems/1/Processors" },
              "Memory": { "@odata.id": "/redfish/v1/Systems/1/Memory" },
              "Storage": { "@odata.id": "/redfish/v1/Systems/1/Storage" } }
            """,
        ["/redfish/v1/Systems/1/Processors"] = Collection("/redfish/v1/Systems/1/Processors/CPU0"),
        ["/redfish/v1/Systems/1/Processors/CPU0"] = Item("CPU0"),
        ["/redfish/v1/Systems/1/Memory"] = Collection("/redfish/v1/Systems/1/Memory/DIMM0", "/redfish/v1/Systems/1/Memory/DIMM1"),
        ["/redfish/v1/Systems/1/Memory/DIMM0"] = Item("DIMM0", "Warning"),
        ["/redfish/v1/Systems/1/Memory/DIMM1"] = Item("DIMM1", "OK", "Absent"),
        ["/redfish/v1/Systems/1/Storage"] = Collection("/redfish/v1/Systems/1/Storage/RAID"),
        ["/redfish/v1/Systems/1/Storage/RAID"] = """{ "Drives": [ { "@odata.id": "/redfish/v1/Systems/1/Storage/RAID/Drives/0" } ] }""",
        ["/redfish/v1/Systems/1/Storage/RAID/Drives/0"] =
            Item("Disco 0", extra: """, "Model": "DISCO X", "SerialNumber": " S123 ", "FirmwareVersion": "FW9" """),
        ["/redfish/v1/Chassis"] = Collection("/redfish/v1/Chassis/1"),
        ["/redfish/v1/Chassis/1"] = """
            { "Name": "Chasis", "Status": { "State": "Enabled", "Health": "OK", "HealthRollup": "OK" },
              "PowerSubsystem": { "@odata.id": "/redfish/v1/Chassis/1/PowerSubsystem" },
              "ThermalSubsystem": { "@odata.id": "/redfish/v1/Chassis/1/ThermalSubsystem" },
              "Sensors": { "@odata.id": "/redfish/v1/Chassis/1/Sensors" } }
            """,
        ["/redfish/v1/Chassis/1/PowerSubsystem"] = """{ "PowerSupplies": { "@odata.id": "/redfish/v1/Chassis/1/PowerSubsystem/PowerSupplies" } }""",
        ["/redfish/v1/Chassis/1/PowerSubsystem/PowerSupplies"] = Collection("/redfish/v1/Chassis/1/PowerSubsystem/PowerSupplies/0"),
        ["/redfish/v1/Chassis/1/PowerSubsystem/PowerSupplies/0"] = Item("Fuente 0", "Critical"),
        ["/redfish/v1/Chassis/1/ThermalSubsystem"] = """{ "Fans": { "@odata.id": "/redfish/v1/Chassis/1/ThermalSubsystem/Fans" } }""",
        ["/redfish/v1/Chassis/1/ThermalSubsystem/Fans"] = Collection("/redfish/v1/Chassis/1/ThermalSubsystem/Fans/0"),
        ["/redfish/v1/Chassis/1/ThermalSubsystem/Fans/0"] = Item("Ventilador 0"),
        ["/redfish/v1/Chassis/1/Sensors"] = Collection("/redfish/v1/Chassis/1/Sensors/Temp"),
        ["/redfish/v1/Chassis/1/Sensors/Temp"] = Item("Temperatura"),
        ["/redfish/v1/Managers"] = Collection("/redfish/v1/Managers/BMC"),
        ["/redfish/v1/Managers/BMC"] = """{ "LogServices": { "@odata.id": "/redfish/v1/Managers/BMC/LogServices" } }""",
        ["/redfish/v1/Managers/BMC/LogServices"] = Collection("/redfish/v1/Managers/BMC/LogServices/SEL"),
        ["/redfish/v1/Managers/BMC/LogServices/SEL"] = """{ "Entries": { "@odata.id": "/redfish/v1/Managers/BMC/LogServices/SEL/Entries" } }""",
        ["/redfish/v1/Managers/BMC/LogServices/SEL/Entries"] = """
            { "Members": [ { "Created": "2026-06-29T10:00:00+00:00", "Severity": "Critical" },
                           { "Created": "2026-06-29T11:00:00+00:00", "Severity": "OK" } ] }
            """,
    };

    private static Func<string, CancellationToken, Task<RedfishResponse>> Bmc(
        Dictionary<string, string> data, List<string>? requested = null) => (path, _) =>
    {
        requested?.Add(path);
        return Task.FromResult(data.TryGetValue(path, out var json)
            ? new RedfishResponse(JsonDocument.Parse(json), null)
            : new RedfishResponse(null, "el BMC respondió 404"));
    };

    private static Task<RedfishWalk> Walk(Dictionary<string, string> data, List<string>? requested = null) =>
        RedfishWalker.WalkAsync(Bmc(data, requested), CancellationToken.None);

    [Fact]
    public async Task Server_IsReadCompletely()
    {
        var walk = await Walk(Server());

        Assert.Null(walk.Error);
        Assert.True(walk.Complete);
        Assert.Equal(
            [
                RedfishKind.System, RedfishKind.Processor, RedfishKind.Memory, RedfishKind.Memory, RedfishKind.Drive,
                RedfishKind.Chassis, RedfishKind.PowerSupply, RedfishKind.Fan, RedfishKind.Sensor,
            ],
            walk.Resources.Select(r => r.Kind));
        var system = walk.Resources[0];
        Assert.Equal(("Servidor", "OK", "Warning", "Enabled"), (system.Name, system.Health, system.HealthRollup, system.State));
        Assert.Equal(2, walk.Log.Count);
        Assert.Equal("Critical", walk.Log[0].Severity);
    }

    [Fact]
    public async Task DriveId_MatchesTheSmartId_AndOthersUseTheirPath()
    {
        var walk = await Walk(Server());

        Assert.Equal("DISCO X:S123", walk.Resources.Single(r => r.Kind == RedfishKind.Drive).StableId);
        Assert.Equal("FW9", walk.Resources.Single(r => r.Kind == RedfishKind.Drive).Firmware);
        Assert.Equal(
            "redfish:/redfish/v1/Systems/1/Processors/CPU0",
            walk.Resources.Single(r => r.Kind == RedfishKind.Processor).StableId);
    }

    [Fact]
    public async Task OldPowerAndThermal_AreUsedWhenNewOnesAreMissing()
    {
        var data = Server();
        data["/redfish/v1/Chassis/1"] = """
            { "Name": "Chasis", "Status": { "State": "Enabled", "Health": "OK" },
              "Power": { "@odata.id": "/redfish/v1/Chassis/1/Power" }, "Thermal": { "@odata.id": "/redfish/v1/Chassis/1/Thermal" } }
            """;
        data["/redfish/v1/Chassis/1/Power"] = """
            { "PowerSupplies": [ { "@odata.id": "/redfish/v1/Chassis/1/Power#/PowerSupplies/0", "Name": "PSU1",
                                   "Status": { "State": "Enabled", "Health": "Warning" } } ] }
            """;
        data["/redfish/v1/Chassis/1/Thermal"] = """
            { "Fans": [ { "@odata.id": "/redfish/v1/Chassis/1/Thermal#/Fans/0", "Name": "Fan1", "Status": { "State": "Enabled", "Health": "OK" } } ],
              "Temperatures": [ { "@odata.id": "/redfish/v1/Chassis/1/Thermal#/Temperatures/0", "Name": "Inlet", "Status": { "State": "Enabled", "Health": "OK" } } ] }
            """;

        var walk = await Walk(data);

        var psu = walk.Resources.Single(r => r.Kind == RedfishKind.PowerSupply);
        Assert.Equal(("PSU1", "Warning", "redfish:/redfish/v1/Chassis/1/Power#/PowerSupplies/0"), (psu.Name, psu.Health, psu.StableId));
        Assert.Contains(walk.Resources, r => r.Kind == RedfishKind.Fan && r.Name == "Fan1");
        Assert.Contains(walk.Resources, r => r.Kind == RedfishKind.Sensor && r.Name == "Inlet");
        Assert.True(walk.Complete);
    }

    [Fact]
    public async Task NextLink_IsFollowed()
    {
        var data = Server();
        data["/redfish/v1/Systems/1/Memory"] = """
            { "Members": [ { "@odata.id": "/redfish/v1/Systems/1/Memory/DIMM0" } ],
              "Members@odata.nextLink": "/redfish/v1/Systems/1/Memory?$skip=1" }
            """;
        data["/redfish/v1/Systems/1/Memory?$skip=1"] = Collection("/redfish/v1/Systems/1/Memory/DIMM1");

        var walk = await Walk(data);

        Assert.Equal(2, walk.Resources.Count(r => r.Kind == RedfishKind.Memory));
    }

    [Fact]
    public async Task LoopAndForeignLinks_AreNotFollowed()
    {
        var data = Server();
        data["/redfish/v1/Systems"] = Collection(
            "/redfish/v1/Systems/1", "/redfish/v1/Systems/1", "https://203.0.113.5/redfish/v1/Systems/9", "/otra/ruta");
        var requested = new List<string>();

        var walk = await Walk(data, requested);

        Assert.Single(walk.Resources, r => r.Kind == RedfishKind.System);
        Assert.Equal(requested.Distinct().Count(), requested.Count);
        Assert.All(requested, path => Assert.StartsWith("/redfish/v1", path));
    }

    [Fact]
    public async Task TooManyResources_IsIncomplete()
    {
        var data = Server();
        var members = Enumerable.Range(0, RedfishWalker.MaxResources + 5).Select(i => $"/redfish/v1/Systems/1/Memory/D{i}").ToArray();
        data["/redfish/v1/Systems/1/Memory"] = Collection(members);
        foreach (var member in members)
            data[member] = Item(member);

        var walk = await Walk(data);

        Assert.False(walk.Complete);
        Assert.True(walk.Resources.Count <= RedfishWalker.MaxResources);
    }

    [Fact]
    public async Task MissingSubResource_IsIncomplete_RootErrorIsAnError()
    {
        var data = Server();
        data.Remove("/redfish/v1/Systems/1/Processors/CPU0");
        Assert.False((await Walk(data)).Complete);

        var failed = await RedfishWalker.WalkAsync(
            (_, _) => Task.FromResult(new RedfishResponse(null, "credenciales rechazadas (401)")), CancellationToken.None);
        Assert.Equal("credenciales rechazadas (401)", failed.Error);
        Assert.Empty(failed.Resources);
    }

    [Fact]
    public async Task LongLog_IsLimitedButStillComplete()
    {
        var data = Server();
        var entries = string.Join(", ", Enumerable.Range(0, RedfishWalker.MaxLogEntries + 10)
            .Select(i => $$"""{ "Created": "2026-06-29T10:00:00+00:00", "Severity": "OK" }"""));
        data["/redfish/v1/Managers/BMC/LogServices/SEL/Entries"] = $$"""{ "Members": [ {{entries}} ] }""";

        var walk = await Walk(data);

        Assert.Equal(RedfishWalker.MaxLogEntries, walk.Log.Count);
        Assert.True(walk.LogTruncated);
        Assert.True(walk.Complete);
    }
}
