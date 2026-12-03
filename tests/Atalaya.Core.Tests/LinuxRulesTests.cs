using System.Text.Json.Nodes;
using Atalaya.Core;

namespace Atalaya.Tests;

public sealed class LinuxRulesTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly AtalayaConfig Config = AtalayaConfig.Parse(LinuxJson, LinuxRules.RequiredMetrics);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");
    private readonly Dictionary<string, Func<Task<string?>>> _plugins;
    private readonly List<string> _calls = [];
    private List<SensorChipInput> _chips = [Cpu(50, 50), Board(900)];
    private RasdaemonInput _rasdaemon = new("invocacion-1", true, []);
    private HistoryStore _history;
    private CollectorCycle _cycle;

    public LinuxRulesTests()
    {
        Directory.CreateDirectory(_directory);
        _plugins = new()
        {
            [PluginNames.Machine] = () => Output<bool?>(false),
            [PluginNames.Sensors] = () => Output(_chips),
            [PluginNames.Throttling] = () => Output(new ThrottleInput("arranque-1", [new(0, 5, 5)])),
            [PluginNames.Edac] = () => Output(new EdacInput("arranque-1", [])),
            [PluginNames.Smbios] = () => Output(new SmbiosMemoryInput([new("DIMM_A1", 16)], HasEcc: false)),
            [PluginNames.Rasdaemon] = () => Output(_rasdaemon),
            [PluginNames.Network] = () => Output(new List<NetworkAdapterInput>()),
            [PluginNames.Battery] = () => Output(new List<BatteryInput>()),
            [PluginNames.Gpu] = () => Output(new GpuPluginResult([], 0)),
        };
        (_history, _cycle) = Create();
    }

    private static string WindowsJson => ReadFile("atalaya.json");

    private static string LinuxJson => ReadFile("atalaya.linux.json");

    public void Dispose()
    {
        _history.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private static string ReadFile(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name));

    private static Task<string?> Output<T>(T value) => Task.FromResult<string?>(PluginOutput.ToJson(value));

    private static SensorChipInput Cpu(params int[] cores) => new(
        "coretemp", "platform/coretemp.0",
        [
            .. cores.Select((value, core) => new SensorInput(
                SensorKind.Temperature, core + 2, $"Core {core}", new() { ["input"] = value, ["crit"] = 100 })),
        ]);

    private static SensorChipInput Board(int rpm) => new(
        "nct6775", "platform/nct6775.656",
        [new(SensorKind.Fan, 1, null, new() { ["input"] = rpm, ["min"] = 500 })]);

    private (HistoryStore, CollectorCycle) Create()
    {
        var history = new HistoryStore(Path.Combine(_directory, "history.db"));
        var cycle = new CollectorCycle(
            Config, history, Path.Combine(_directory, "smart.json"), Path.Combine(_directory, "logs"), "0.3.0",
            new LinuxRules(Config, history, "0.3.0"), (name, _) =>
            {
                lock (_calls)
                    _calls.Add(name);
                return _plugins[name]();
            });
        return (history, cycle);
    }

    private Task<MachineSnapshot> Run(double minutes) =>
        _cycle.RunAsync(Now.AddMinutes(minutes), true, CancellationToken.None);

    private static ComponentSnapshot Component(MachineSnapshot snapshot, string name) =>
        snapshot.Components.Single(c => c.Name == name);

    [Fact]
    public async Task HealthyCpuAndSensors_AreOk_ButMemoryIsNot()
    {
        await Run(0);
        var snapshot = await Run(1);

        Assert.Equal(HealthStatus.Ok, Component(snapshot, "cpu").Status);
        Assert.Equal(HealthStatus.Ok, Component(snapshot, "sensors").Status);

        // Sin una prueba de memoria, la RAM no puede salir en OK.
        var memory = Component(snapshot, "memory");
        Assert.Equal(HealthStatus.Unknown, memory.Status);
        Assert.Equal(
            UnknownReason.MemoryTestMissing, memory.Readings.Single(r => r.Metric == "memory.test.failed").Reason);
        var all = snapshot.Components.SelectMany(c => c.Readings).ToList();
        Assert.DoesNotContain(all, r => r.Reason == UnknownReason.NoReader);
        // No hay restos de las reglas de Windows.
        Assert.DoesNotContain(
            all,
            r => r.Metric.StartsWith("whea.", StringComparison.Ordinal) || r.Metric == "memory.crashes"
                || r.DataSource == "MemoryDiagnostics-Results");
    }

    [Fact]
    public async Task CA03_TwoCriticalSensors_CreateTwoAlertsEvenAfterRestart()
    {
        await Run(0);
        _chips = [Cpu(100, 100), Board(900)];

        var alerts = (await Run(1)).Alerts.Where(a => a.Severity == HealthStatus.Critical).ToList();
        Assert.Equal(
            ["cpu.temperature.Core 0", "cpu.temperature.Core 1"],
            alerts.Select(a => a.Metric).Order(StringComparer.Ordinal));

        _history.Dispose();
        (_history, _cycle) = Create();
        var after = await Run(2);

        Assert.Equal(HealthStatus.Critical, after.Status);
        Assert.Equal(alerts, after.Alerts.Where(a => a.Severity == HealthStatus.Critical));
    }

    [Fact]
    public async Task ManualTest_AllowsOk_AndMachineCheckIsCriticalInTheNextCycle()
    {
        Assert.True(ManualMemoryTest.Register(_history, Now.AddDays(-1), MemoryTestOutcome.Passed, Now));
        await Run(0);
        var healthy = await Run(1);
        Assert.Equal(HealthStatus.Ok, Component(healthy, "memory").Status);
        Assert.Equal(HealthStatus.Ok, Component(healthy, "cpu").Status);

        _rasdaemon = _rasdaemon with { Events = [new(Now.AddMinutes(1.5), MachineCheckKind.Uncorrected)] };
        var snapshot = await Run(2);

        Assert.Equal(HealthStatus.Critical, Component(snapshot, "cpu").Status);
        Assert.Single(snapshot.Alerts, a => a.Metric == "cpu.mce.uncorrected");
    }

    [Theory]
    [InlineData(PluginNames.Sensors, "cpu.temperature.read", "sensors.read")]
    [InlineData(PluginNames.Throttling, "cpu.throttling.count_1h", null)]
    [InlineData(PluginNames.Rasdaemon, "cpu.mce.read", null)]
    [InlineData(PluginNames.Smbios, "memory.missing_modules", "memory.edac.read")]
    public async Task CA07_FailedPlugin_OnlyAffectsItsData(string plugin, string metric, string? otherMetric)
    {
        await Run(0);
        _plugins[plugin] = () => Task.FromResult<string?>(null);

        var readings = (await Run(1)).Components.SelectMany(c => c.Readings).ToList();

        Assert.Equal(UnknownReason.ReadFailed, readings.Single(r => r.Metric == metric).Reason);
        if (otherMetric is not null)
            Assert.Equal(UnknownReason.ReadFailed, readings.Single(r => r.Metric == otherMetric).Reason);
        Assert.Contains(
            readings,
            r => r.Status == HealthStatus.Ok
                && r.Metric == (otherMetric is null ? "sensors.fan.nct6775.fan1" : "cpu.throttling.count_1h"));
    }

    [Fact]
    public async Task BatteryAndNetwork_ShowTheLinuxSource()
    {
        _plugins[PluginNames.Battery] = () => Output(new List<BatteryInput> { new("BAT0", 100, 90, 10) });
        _plugins[PluginNames.Network] = () => Output(new List<NetworkAdapterInput> { new("net:x", true, true, 1000, true, 0, 0, 0, 0, 0) });

        var readings = (await Run(0)).Components.SelectMany(c => c.Readings).ToList();

        Assert.All(readings.Where(r => r.Metric.StartsWith("battery.", StringComparison.Ordinal)), r => Assert.Equal("power_supply", r.DataSource));
        Assert.All(readings.Where(r => r.Metric.StartsWith("network.", StringComparison.Ordinal)), r => Assert.Equal("/sys/class/net", r.DataSource));
    }

    [Fact]
    public async Task CA05_SystemAndCommonReaders_StartTogether()
    {
        var release = new TaskCompletionSource<string?>();
        foreach (var name in _plugins.Keys)
            _plugins[name] = () => release.Task;

        var cycle = Run(0);
        lock (_calls)
        {
            Assert.Equal(
                [
                    PluginNames.Battery, PluginNames.Edac, PluginNames.Gpu, PluginNames.Machine,
                    PluginNames.Network, PluginNames.Rasdaemon, PluginNames.Sensors, PluginNames.Smbios,
                    PluginNames.Throttling,
                ],
                _calls.Order(StringComparer.Ordinal));
        }

        release.SetResult(null);
        Assert.Equal(HealthStatus.Unknown, (await cycle).Status);
    }

    [Fact]
    public void Config_RequiresOnlyTheMetricsOfItsSystem()
    {
        Assert.Equal(
            new Threshold(ThresholdOperator.AtLeast, Warning: 3), Config.ThresholdFor("cpu.throttling.count_1h"));
        // La configuración actual de Windows, sin datos de Linux, sigue siendo válida.
        Assert.Null(AtalayaConfig.Parse(WindowsJson).ThresholdFor("cpu.throttling.count_1h"));

        Assert.Throws<InvalidDataException>(() => AtalayaConfig.Parse(LinuxJson));
        var error = Assert.Throws<InvalidDataException>(
            () => AtalayaConfig.Parse(WindowsJson, LinuxRules.RequiredMetrics));
        Assert.Contains("cpu.throttling.count_1h", error.Message);
    }

    [Fact]
    public void Configs_HaveTheSameCommonValues()
    {
        static JsonObject Common(string json)
        {
            var root = JsonNode.Parse(json)!.AsObject();
            var thresholds = root["thresholds"]!.AsObject();
            foreach (var metric in WindowsRules.RequiredMetrics.Concat(LinuxRules.RequiredMetrics))
                thresholds.Remove(metric);
            thresholds.Remove(CpuEvaluator.FirmwareLimitMetric);
            // Los límites de temperatura de cada CPU solo existen en Linux.
            var models = root["modelThresholds"]!.AsObject();
            foreach (var (model, overrides) in models.ToList())
            {
                overrides!.AsObject().Remove(LinuxSensorEvaluator.CpuTemperature);
                if (overrides.AsObject().Count == 0)
                    models.Remove(model);
            }

            return root;
        }

        Assert.Equal(Common(WindowsJson).ToJsonString(), Common(LinuxJson).ToJsonString());
    }
}
