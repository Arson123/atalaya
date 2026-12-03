using Atalaya.Core;

namespace Atalaya.Tests;

public sealed class CollectorCycleTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly AtalayaConfig Config = AtalayaConfig.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "atalaya.json")));

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");
    private readonly Dictionary<string, Func<Task<string?>>> _plugins;
    private readonly List<string> _calls = [];
    private MemoryInput _memory = new(
        [new("DIMM_A", 16)], null, false, [new(Now.AddDays(-1), MemoryTestOutcome.Passed)], [], [], []);
    private HistoryStore _history;
    private CollectorCycle _cycle;

    public CollectorCycleTests()
    {
        Directory.CreateDirectory(_directory);
        _plugins = new()
        {
            [PluginNames.Machine] = () => Output<bool?>(false),
            [PluginNames.Memory] = () => Output(_memory),
            [PluginNames.Network] = () => Output(new List<NetworkAdapterInput>()),
            [PluginNames.Battery] = () => Output(new List<BatteryInput>()),
            [PluginNames.Gpu] = () => Output(new GpuPluginResult([], 0)),
            [PluginNames.Disks] = () => Output(
                new List<WindowsDiskInput> { new("MODELO:A", "MODELO", 0, false) }),
            [PluginNames.Raid] = () => Output(new List<RaidVolumeInput>()),
        };
        (_history, _cycle) = Create();
    }

    private string SmartPath => Path.Combine(_directory, "smart.json");

    private string LogDirectory => Path.Combine(_directory, "logs");

    public void Dispose()
    {
        _history.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private static Task<string?> Output<T>(T value) => Task.FromResult<string?>(PluginOutput.ToJson(value));

    private (HistoryStore, CollectorCycle) Create()
    {
        var history = new HistoryStore(Path.Combine(_directory, "history.db"));
        var rules = new WindowsRules(Config, history, "0.1.0");
        return (history, new CollectorCycle(Config, history, SmartPath, LogDirectory, "0.1.0", rules, (name, _) =>
        {
            lock (_calls)
                _calls.Add(name);
            return _plugins[name]();
        }));
    }

    private void Restart()
    {
        _history.Dispose();
        (_history, _cycle) = Create();
    }

    private void WriteSmart(double minutes, int pending = 0) => SmartReport.Write(SmartPath, new(
        Now.AddMinutes(minutes),
        [
            new(new("/dev/sda", "ata"), SmartctlOutcome.Read,
                $$"""
                {
                  "device": { "protocol": "ATA" }, "model_name": "MODELO", "serial_number": "A",
                  "smart_status": { "passed": true },
                  "ata_smart_attributes": { "table": [
                    { "id": 197, "name": "Current_Pending_Sector", "raw": { "value": {{pending}}, "string": "{{pending}}" } } ] },
                  "ata_smart_self_test_log": { "standard": { "count": 0 } }
                }
                """),
        ]));

    private Task<MachineSnapshot> Run(double minutes, bool subscribed = true) =>
        _cycle.RunAsync(Now.AddMinutes(minutes), subscribed, CancellationToken.None);

    private static ComponentSnapshot Component(MachineSnapshot snapshot, string name) =>
        snapshot.Components.Single(c => c.Name == name);

    private static SnapshotReading Growth(MachineSnapshot snapshot) =>
        Component(snapshot, "disk").Readings.Single(r => r.Metric == "ata.197.growth");

    private async Task<MachineSnapshot> RunTwoHealthyReports()
    {
        WriteSmart(0);
        await Run(0);
        WriteSmart(30);
        return await Run(30);
    }

    [Fact]
    public async Task HealthyMachine_IsOkAfterSecondSmartReport()
    {
        WriteSmart(0);
        Assert.Equal(HealthStatus.Unknown, (await Run(0)).Status);

        WriteSmart(30);
        var snapshot = await Run(30);

        Assert.Equal(HealthStatus.Ok, snapshot.Status);
        Assert.Equal(Now.AddMinutes(30), snapshot.Timestamp);
        Assert.Empty(snapshot.Alerts);
    }

    [Fact]
    public async Task SameSmartReport_IsNeverASecondReading()
    {
        WriteSmart(0);
        for (var minute = 0; minute <= 5; minute++)
            Assert.Equal(UnknownReason.AwaitingSecondReading, Growth(await Run(minute)).Reason);

        // Tampoco después de reiniciar el servicio.
        Restart();
        var snapshot = await Run(6);
        Assert.Equal(UnknownReason.AwaitingSecondReading, Growth(snapshot).Reason);
        Assert.Equal(Now, Growth(snapshot).Timestamp);
    }

    [Fact]
    public async Task WindowsDisks_AreReadOnlyWithEachNewReport()
    {
        WriteSmart(0);
        for (var minute = 0; minute < 5; minute++)
            await Run(minute);
        Assert.Single(_calls, PluginNames.Disks);

        WriteSmart(30);
        await Run(30);
        Assert.Equal(2, _calls.Count(c => c == PluginNames.Disks));
    }

    [Theory]
    [InlineData(PluginNames.Memory, "memory")]
    [InlineData(PluginNames.Network, "network")]
    [InlineData(PluginNames.Battery, "battery")]
    [InlineData(PluginNames.Gpu, "gpu")]
    [InlineData(PluginNames.Machine, "machine")]
    public async Task CA07_FailedPlugin_OnlyMakesItsComponentUnknown(string plugin, string component)
    {
        await RunTwoHealthyReports();
        Func<Task<string?>>[] failures =
        [
            () => Task.FromResult<string?>(null),
            () => Task.FromResult<string?>("salida dañada"),
            () => Task.FromException<string?>(new InvalidOperationException("fallo simulado")),
            () => throw new InvalidOperationException("fallo simulado"),
        ];

        foreach (var failure in failures)
        {
            _plugins[plugin] = failure;
            var snapshot = await Run(31);

            Assert.Equal(HealthStatus.Unknown, snapshot.Status);
            Assert.Equal(HealthStatus.Unknown, Component(snapshot, component).Status);
            Assert.Equal(HealthStatus.Ok, Component(snapshot, "disk").Status);
        }
    }

    [Fact]
    public async Task CA01_MissingOrOldSmartReport_IsUnknownNotLastOk()
    {
        Assert.Equal(HealthStatus.Unknown, Component(await Run(0), "disk").Status);
        Assert.Equal(HealthStatus.Ok, Component(await RunTwoHealthyReports(), "disk").Status);

        // El lector SMART dejó de funcionar.
        var old = await Run(30 + (2 * Config.SmartIntervalSeconds / 60) + 10);
        Assert.Equal(HealthStatus.Unknown, Component(old, "disk").Status);

        File.Delete(SmartPath);
        Assert.Equal(HealthStatus.Unknown, Component(await Run(120), "disk").Status);
    }

    [Fact]
    public async Task RG04_CriticalDiskInAProtectedVolume_IsWarningInTheSummary_ButStillAlerts()
    {
        _plugins[PluginNames.Raid] = () => Output(new List<RaidVolumeInput>
        {
            new("VOL-1", "md0", "raid1", 1, 0, RaidState.Ok, [new("MODELO:A", true)]),
        });
        await RunTwoHealthyReports();
        WriteSmart(60, pending: 1);

        var snapshot = await Run(60);

        var disk = Component(snapshot, "disk");
        Assert.Equal(HealthStatus.Warning, disk.Status);
        Assert.Equal(HealthStatus.Warning, snapshot.Status);
        Assert.Contains(disk.Readings, r => r.Metric == "ata.197.growth" && r.Status == HealthStatus.Critical);
        Assert.Contains(disk.Readings, r => r.Metric == "raid.volume" && r.Status == HealthStatus.Warning);
        Assert.Contains(snapshot.Alerts, a => a.Metric == "ata.197.growth" && a.Severity == HealthStatus.Critical);
    }

    [Fact]
    public async Task BmcReport_ShowsThePowerComponent_AndItsDrivesAlert()
    {
        var reportPath = Path.Combine(_directory, "bmc.json");
        var config = Config with { Bmc = new BmcSettings("https://192.0.2.10", new string((char)65, 64)) };
        var cycle = new CollectorCycle(
            config, _history, SmartPath, LogDirectory, "0.1.0", new WindowsRules(config, _history, "0.1.0"),
            (name, _) => _plugins[name](), reportPath);
        Atalaya.Core.Redfish.BmcReport.Write(reportPath, new(
            Now, null, true, false,
            [
                new(Atalaya.Core.Redfish.RedfishKind.PowerSupply, "/redfish/v1/PSU0", "redfish:/redfish/v1/PSU0", null, "PSU0", "Enabled", "OK", null),
                new(Atalaya.Core.Redfish.RedfishKind.Drive, "/redfish/v1/D0", "MODELO:B", "MODELO", "Disco", "Enabled", "Critical", null),
            ],
            []));

        var snapshot = await cycle.RunAsync(Now.AddMinutes(1), true, CancellationToken.None);

        Assert.Equal(HealthStatus.Ok, Component(snapshot, "power").Status);
        Assert.Contains(snapshot.Alerts, a => a.Metric == "bmc.drive.Disco" && a.Severity == HealthStatus.Critical);
    }

    [Fact]
    public async Task Metrics_AreWrittenOnlyWhenEnabled()
    {
        var metricsPath = Path.Combine(_directory, "atalaya.prom");
        CollectorCycle Cycle(AtalayaConfig config) => new(
            config, _history, SmartPath, LogDirectory, "0.1.0", new WindowsRules(config, _history, "0.1.0"),
            (name, _) => _plugins[name](), metricsPath: metricsPath);

        await Cycle(Config).RunAsync(Now, true, CancellationToken.None);
        Assert.False(File.Exists(metricsPath));

        await Cycle(Config with { ExportMetrics = true }).RunAsync(Now.AddMinutes(1), true, CancellationToken.None);
        Assert.Contains("atalaya_machine_status ", File.ReadAllText(metricsPath));
        Assert.False(File.Exists(metricsPath + ".tmp"));
    }

    private string BmcPath => Path.Combine(_directory, "bmc.json");

    /// <summary>Ciclo con un BMC configurado: lee su informe además del SMART.</summary>
    private void UseBmc() => _cycle = new CollectorCycle(
        Config with { Bmc = new BmcSettings("https://192.0.2.10", new string((char)65, 64)) }, _history, SmartPath,
        LogDirectory, "0.1.0", new WindowsRules(Config, _history, "0.1.0"), (name, _) => _plugins[name](), BmcPath);

    /// <summary>El BMC informa del disco «id» (mismo ID que SMART si es MODELO:A).</summary>
    private void WriteBmcDrive(double minutes, string id, string health) => Atalaya.Core.Redfish.BmcReport.Write(BmcPath, new(
        Now.AddMinutes(minutes), null, true, false,
        [new(Atalaya.Core.Redfish.RedfishKind.Drive, "/redfish/v1/" + id, id, "MODELO", "Disco", "Enabled", health, null)], []));

    private static int AlertsFor(MachineSnapshot snapshot, string metricPrefix) =>
        snapshot.Alerts.Count(a => a.Metric.StartsWith(metricPrefix, StringComparison.Ordinal) && a.Severity != HealthStatus.Unknown);

    [Fact]
    public async Task SameDisk_FromSmartAndBmc_AlertsOnce()
    {
        UseBmc();
        WriteBmcDrive(0, "MODELO:A", "OK");
        await RunTwoHealthyReports();
        WriteSmart(60, pending: 1);
        await Run(60);

        WriteBmcDrive(61, "MODELO:A", "Critical");
        var snapshot = await Run(61);

        Assert.Equal(0, AlertsFor(snapshot, "bmc.drive."));
        // La lectura del BMC se sigue viendo en Critical.
        Assert.Contains(Component(snapshot, "disk").Readings, r => r.Metric == "bmc.drive.Disco" && r.Status == HealthStatus.Critical);

        WriteBmcDrive(62, "MODELO:A", "Warning");
        Assert.Equal(0, AlertsFor(await Run(62), "bmc.drive."));
    }

    [Fact]
    public async Task MoreSevereFromTheOtherSource_StillAlerts_AndOtherDisksToo()
    {
        UseBmc();
        WriteBmcDrive(0, "MODELO:A", "OK");
        await RunTwoHealthyReports();
        WriteBmcDrive(40, "MODELO:A", "Warning");
        Assert.Equal(1, AlertsFor(await Run(40), "bmc.drive."));

        WriteSmart(60, pending: 1);
        var snapshot = await Run(60);
        Assert.Equal(1, AlertsFor(snapshot, "ata.197.growth"));

        WriteBmcDrive(61, "OTRO:Z", "Critical");
        Assert.Equal(2, AlertsFor(await Run(61), "bmc.drive."));
    }

    [Fact]
    public async Task TwoProblemsFromTheSameSource_AlertSeparately()
    {
        UseBmc();
        WriteBmcDrive(0, "MODELO:A", "OK");
        await RunTwoHealthyReports();
        WriteSmart(60, pending: 1);

        var snapshot = await Run(60);

        Assert.Equal(1, AlertsFor(snapshot, "ata.197.growth"));
        Assert.Equal(1, AlertsFor(snapshot, "ata.197.raw"));
    }

    [Fact]
    public async Task CA03_Growth_CreatesOneAlertEvenAfterRestart()
    {
        await RunTwoHealthyReports();
        WriteSmart(60, pending: 1);

        var alerts = (await Run(60)).Alerts;
        var critical = Assert.Single(alerts, a => a.Severity == HealthStatus.Critical);
        Assert.Equal("ata.197.growth", critical.Metric);
        Assert.Equal("disk", critical.Component);
        Assert.Contains("límite", critical.Explanation);

        await Run(61);
        Restart();
        var after = await Run(62);

        Assert.Equal(HealthStatus.Critical, after.Status);
        Assert.Equal(alerts, after.Alerts);
    }

    [Fact]
    public async Task RepeatedSmartReport_DoesNotCloseAlert()
    {
        await RunTwoHealthyReports();
        WriteSmart(60, pending: 1);
        await Run(60);
        WriteSmart(90, pending: 0);
        for (var minute = 90; minute < 100; minute++)
            await Run(minute);

        // Solo hubo una lectura OK nueva, así que la alerta de 197 > 0 sigue abierta y no se repite.
        WriteSmart(120, pending: 1);
        Assert.Single((await Run(120)).Alerts, a => a.Metric == "ata.197.raw");
    }

    [Fact]
    public async Task CA05_Whea18_IsCriticalInTheNextCycle()
    {
        await RunTwoHealthyReports();
        _memory = _memory with { WheaEvents = [new(Now.AddMinutes(30), 18)] };

        var snapshot = await Run(30.5);

        Assert.Equal(HealthStatus.Critical, Component(snapshot, "cpu").Status);
        Assert.Single(snapshot.Alerts, a => a.Metric == "whea.18.count");
    }

    [Fact]
    public async Task FailedEventSubscription_IsVisible()
    {
        await RunTwoHealthyReports();

        var snapshot = await Run(31, subscribed: false);

        Assert.Equal(HealthStatus.Unknown, snapshot.Status);
        Assert.Equal(
            UnknownReason.ReadFailed,
            Component(snapshot, "cpu").Readings.Single(r => r.Metric == "events.subscription").Reason);
    }

    [Fact]
    public async Task UnknownAlert_WaitsForConfiguredCycles()
    {
        await RunTwoHealthyReports();
        _plugins[PluginNames.Gpu] = () => Task.FromResult<string?>(null);

        Assert.Empty((await Run(31)).Alerts);
        Assert.Empty((await Run(32)).Alerts);
        Assert.Equal(HealthStatus.Unknown, Assert.Single((await Run(33)).Alerts).Severity);
        Assert.Single((await Run(34)).Alerts);
    }

    [Fact]
    public async Task SourceThatFailsAgainAfterRecovery_AlertsAgain()
    {
        await RunTwoHealthyReports();
        var working = _plugins[PluginNames.Gpu];
        var minute = 31;

        async Task<int> RunCycles(int count, Func<Task<string?>> plugin)
        {
            _plugins[PluginNames.Gpu] = plugin;
            MachineSnapshot? snapshot = null;
            for (var i = 0; i < count; i++)
                snapshot = await Run(minute++);
            return snapshot!.Alerts.Count;
        }

        Task<string?> Broken() => Task.FromResult<string?>(null);

        Assert.Equal(1, await RunCycles(3, Broken));
        // Una recuperación breve no basta para volver a avisar.
        Assert.Equal(1, await RunCycles(1, working));
        Assert.Equal(1, await RunCycles(3, Broken));
        Assert.Equal(1, await RunCycles(3, working));
        Assert.Equal(2, await RunCycles(3, Broken));
    }

    [Fact]
    public async Task Log_RecordsChangesInsteadOfEveryCycle()
    {
        await RunTwoHealthyReports();
        int Lines() => Directory.GetFiles(LogDirectory).Sum(f => File.ReadAllLines(f).Length);
        var before = Lines();

        for (var minute = 31; minute < 36; minute++)
            await Run(minute);
        Assert.Equal(before, Lines());

        _memory = _memory with { WheaEvents = [new(Now.AddMinutes(36), 18)] };
        await Run(36);
        Assert.Equal(before + 1, Lines());
    }

    [Fact]
    public async Task SmartReaderUsage_IsStoredWithEachReport_AndInvalidUsageDoesNotHideDisks()
    {
        var usage = new UsageSample("0.1.0", Now, 60, 1, 1000, 8);
        SmartReport.Write(SmartPath, new(Now, [], usage));
        await Run(0);
        Assert.Equal((UsageServices.SmartReader, usage), Assert.Single(_history.ReadUsage("0.1.0")));

        var updated = usage with { ActiveSeconds = 120 };
        SmartReport.Write(SmartPath, new(Now.AddMinutes(30), [], updated));
        await Run(30);
        Assert.Equal((UsageServices.SmartReader, updated), Assert.Single(_history.ReadUsage("0.1.0")));

        SmartReport.Write(SmartPath, new(Now.AddMinutes(60), null, usage with { ActiveSeconds = -1 }));
        Assert.Equal(HealthStatus.Unknown, Component(await Run(60), "disk").Status);
        Assert.Equal(updated, Assert.Single(_history.ReadUsage("0.1.0")).Sample);
    }

    // Caso real (02/12/2026): al volver de Ubuntu, Windows arrancó con el reloj 5 h adelantado y lo corrigió
    // minutos después. El informe de esos minutos no debe impedir guardar los siguientes.
    [Fact]
    public async Task ReportFromAClockAhead_DoesNotBlockLaterReports()
    {
        var usage = new UsageSample("0.1.0", Now.AddHours(5), 60, 1, 1000, 8);
        SmartReport.Write(SmartPath, new(Now.AddHours(5), [], usage));
        await Run(5 * 60);

        var corrected = usage with { ActiveSeconds = 1860 };
        SmartReport.Write(SmartPath, new(Now.AddMinutes(30), [], corrected));
        await Run(30);

        Assert.Equal(corrected, Assert.Single(_history.ReadUsage("0.1.0")).Sample);
    }

    [Fact]
    public async Task VirtualMachine_IsUnknown()
    {
        await RunTwoHealthyReports();
        _plugins[PluginNames.Machine] = () => Output<bool?>(true);

        Assert.Equal(HealthStatus.Unknown, (await Run(31)).Status);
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
                [PluginNames.Battery, PluginNames.Gpu, PluginNames.Machine, PluginNames.Memory, PluginNames.Network],
                _calls.Order(StringComparer.Ordinal));
        }

        release.SetResult(null);
        Assert.Equal(HealthStatus.Unknown, (await cycle).Status);
    }

    [Fact]
    public async Task Cancellation_StopsTheCycle()
    {
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _cycle.RunAsync(Now, true, stop.Token));
    }
}
