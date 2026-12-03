using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Atalaya.Core;

namespace Atalaya.Tests;

/// <summary>
/// Compara el resultado completo de Windows con el de la versión 0.2.2 (datos, textos, alertas y orden), para que
/// los cambios de Linux no lo alteren.
/// </summary>
public sealed class WindowsRulesTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");

    public WindowsRulesTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task FullResult_DoesNotChange()
    {
        var config = AtalayaConfig.Parse(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "atalaya.json")));
        var smartPath = Path.Combine(_directory, "smart.json");
        SmartReport.Write(smartPath, new(Now, []));

        var plugins = Healthy();
        using var history = new HistoryStore(Path.Combine(_directory, "history.db"));
        var cycle = new CollectorCycle(
            config, history, smartPath, Path.Combine(_directory, "logs"), "0.2.2",
            new WindowsRules(config, history, "0.2.2"), (name, _) => Task.FromResult(plugins.GetValueOrDefault(name)));

        var snapshots = new JsonArray();
        async Task Run(double minutes, bool subscribed = true)
        {
            var snapshot = await cycle.RunAsync(Now.AddMinutes(minutes), subscribed, CancellationToken.None);
            snapshots.Add(JsonNode.Parse(snapshot.ToJson()));
        }

        await Run(0);
        plugins = WithProblems();
        await Run(1);
        // Todos los lectores fallan, incluida la suscripción a eventos.
        plugins = [];
        for (var minute = 2; minute <= 4; minute++)
            await Run(minute, subscribed: false);

        var expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "windows-0.2.2.json"));
        Assert.Equal(Normalize(expected), Normalize(snapshots.ToJsonString(Indented)));
    }

    private static string Normalize(string text) => text.ReplaceLineEndings("\n").TrimEnd();

    private static Dictionary<string, string> Healthy() => new()
    {
        [PluginNames.Raid] = PluginOutput.ToJson(new List<RaidVolumeInput>()),
        [PluginNames.Machine] = PluginOutput.ToJson<bool?>(false),
        [PluginNames.Memory] = PluginOutput.ToJson(new MemoryInput(
            [new("DIMM_A", 16), new("DIMM_B", 16)], null, true,
            [new(Now.AddDays(-1), MemoryTestOutcome.Passed)], [], [new(Now.AddDays(-2), 17)], [])),
        [PluginNames.Network] = PluginOutput.ToJson(new List<NetworkAdapterInput>
        {
            new("RED-PRUEBA", true, true, 1000, true, 1, 2, 3, 4, 5),
        }),
        [PluginNames.Battery] = PluginOutput.ToJson(new List<BatteryInput> { new("BATERIA-PRUEBA", 100, 90, 12) }),
        [PluginNames.Gpu] = PluginOutput.ToJson(new GpuPluginResult(
            [new("GPU-PRUEBA", "MODELO", 60, 90, 100, 50, 0, 0, SourceValue.NotSupported, 0, 0, 0, SourceValue.Failed)], 1)),
        [PluginNames.Disks] = PluginOutput.ToJson(new List<WindowsDiskInput>
        {
            new("MODELO:A", "MODELO", 0, false),
        }),
    };

    private static Dictionary<string, string> WithProblems() => new()
    {
        [PluginNames.Raid] = PluginOutput.ToJson(new List<RaidVolumeInput>()),
        [PluginNames.Machine] = PluginOutput.ToJson<bool?>(true),
        [PluginNames.Memory] = PluginOutput.ToJson(new MemoryInput(
            [new("DIMM_A", 16)], null, null,
            [new(Now, MemoryTestOutcome.Failed)], [Now.AddDays(-1), Now.AddHours(-1)],
            [
                new(Now, 18), .. Enumerable.Range(0, 5).SelectMany(i => new WheaEvent[]
                {
                    new(Now.AddMinutes(-i), 19), new(Now.AddMinutes(-i), 47),
                }),
            ],
            // Tres episodios del evento 37 en 1 hora, de 16 eventos cada uno.
            [.. Enumerable.Range(0, 3).SelectMany(e => Enumerable.Range(0, 16).Select(i => Now.AddMinutes(-10 * e).AddMilliseconds(i)))])),
        [PluginNames.Network] = PluginOutput.ToJson(new List<NetworkAdapterInput>
        {
            new("RED-PRUEBA", true, true, 100, true, 1, 2, 3, 4, 6),
        }),
        [PluginNames.Battery] = PluginOutput.ToJson(new List<BatteryInput> { new(null, 100, 40, null) }),
        [PluginNames.Gpu] = PluginOutput.ToJson(new GpuPluginResult(
            [new("GPU-PRUEBA", "MODELO", 101, 90, 100, 50, 1, 1, SourceValue.Failed, 1, 1, 1, 8)], 0)),
    };
}
