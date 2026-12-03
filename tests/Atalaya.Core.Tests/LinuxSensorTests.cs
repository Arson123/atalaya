using Atalaya.Core;

namespace Atalaya.Tests;

public sealed class LinuxSensorTests : IDisposable
{
    private const string CpuAddress = "platform/coretemp.0";
    private const string BoardAddress = "platform/nct6775.656";

    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly AtalayaConfig Config = AtalayaConfig.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "atalaya.json")));

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");
    private HistoryStore _history;

    public LinuxSensorTests()
    {
        Directory.CreateDirectory(_directory);
        _history = Open();
    }

    public void Dispose()
    {
        _history.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private HistoryStore Open() => new(Path.Combine(_directory, "history.db"));

    /// <param name="values">Por ejemplo, «input=50 max=80 crit=? max_alarm=0»; «?» es un dato ilegible.</param>
    private static SensorInput Sensor(SensorKind kind, int channel, string? label, string values) => new(
        kind, channel, label,
        values.Split(' ').Select(v => v.Split('=')).ToDictionary(
            v => v[0],
            v => v[1] == "?"
                ? SourceValue.Failed
                : decimal.Parse(v[1], System.Globalization.CultureInfo.InvariantCulture)));

    private static SensorInput Temp(int channel, string? label, string values) =>
        Sensor(SensorKind.Temperature, channel, label, values);

    private static SensorChipInput Cpu(params SensorInput[] sensors) => new("coretemp", CpuAddress, sensors);

    private static SensorChipInput Amd(params SensorInput[] sensors) =>
        new("k10temp", "pci0000:00/0000:00:18.3", sensors);

    private static SensorChipInput Board(params SensorInput[] sensors) => new("nct6775", BoardAddress, sensors);

    private IReadOnlyList<Reading> Evaluate(params SensorChipInput[] chips) => EvaluateAt(0, chips);

    private IReadOnlyList<Reading> EvaluateAt(double days, params SensorChipInput[] chips) =>
        LinuxSensorEvaluator.Evaluate(chips, Now.AddDays(days), "0.3.0", Config, _history);

    private static Reading Single(IEnumerable<Reading> readings, string metric) =>
        Assert.Single(readings, r => r.Metric == metric);

    private static HealthSummary Summary(IEnumerable<Reading> readings, string component) => Rollup.Component(
        [.. readings.Where(r => r.Context.Component == component).Select(r => r.Indicator).OfType<Indicator>()]);

    private static void AssertOnlyInformation(Reading reading)
    {
        Assert.Null(reading.Indicator);
        Assert.NotNull(reading.Value);
    }

    [Theory]
    [InlineData(79.999, HealthStatus.Ok)]
    [InlineData(80, HealthStatus.Warning)]
    [InlineData(99.999, HealthStatus.Warning)]
    [InlineData(100, HealthStatus.Critical)]
    [InlineData(150, HealthStatus.Critical)]
    [InlineData(150.001, HealthStatus.Unknown)]
    [InlineData(-40, HealthStatus.Ok)]
    [InlineData(-40.001, HealthStatus.Unknown)]
    public void Temperature_UsesChipLimitsAndRejectsImpossibleValues(double value, HealthStatus expected)
    {
        var text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var reading = Single(
            Evaluate(Cpu(Temp(1, "Package id 0", $"input={text} max=80 crit=100"))),
            "cpu.temperature.Package id 0");

        Assert.Equal(expected, reading.Indicator!.Status);
        Assert.Equal(expected == HealthStatus.Unknown, reading.Value is null);
        Assert.Equal("cpu", reading.Context.Component);
        Assert.Equal($"hwmon:coretemp:{CpuAddress}", reading.Context.StableId);
    }

    [Theory]
    [InlineData("input=89 emergency=90", HealthStatus.Ok)]
    [InlineData("input=90 emergency=90", HealthStatus.Critical)]
    [InlineData("input=50 max=80 max_alarm=1", HealthStatus.Warning)]
    [InlineData("input=50 max=80 alarm=1", HealthStatus.Warning)]
    [InlineData("input=50 crit=100 crit_alarm=1", HealthStatus.Critical)]
    [InlineData("input=50 emergency_alarm=1", HealthStatus.Critical)]
    [InlineData("input=100 max=80 crit=100 crit_alarm=0", HealthStatus.Critical)]
    [InlineData("input=50 alarm=1", HealthStatus.Warning)]
    [InlineData("input=50 alarm=0", HealthStatus.Ok)]
    public void Temperature_CountsLimitsAndAlarmsSeparately(string values, HealthStatus expected) =>
        Assert.Equal(
            expected,
            Single(Evaluate(Cpu(Temp(1, "Core 0", values))), "cpu.temperature.Core 0").Indicator!.Status);

    [Theory]
    [InlineData("input=500 min=500", HealthStatus.Ok)]
    [InlineData("input=499 min=500", HealthStatus.Warning)]
    [InlineData("input=3000 min=500 max=3000", HealthStatus.Ok)]
    [InlineData("input=3001 min=0 max=3000", HealthStatus.Warning)]
    [InlineData("input=0 min=500 min_alarm=1", HealthStatus.Warning)]
    [InlineData("input=-1 min=500", HealthStatus.Unknown)]
    [InlineData("input=100001 min=500", HealthStatus.Unknown)]
    [InlineData("input=900 min=500 fault=1", HealthStatus.Unknown)]
    [InlineData("input=900 min=500 fault=0", HealthStatus.Ok)]
    [InlineData("input=900 min=500 fault=?", HealthStatus.Unknown)]
    [InlineData("input=900 min=500 fault=2", HealthStatus.Unknown)]
    public void Fan_UsesItsLimitsAndFault(string values, HealthStatus expected) =>
        Assert.Equal(
            expected,
            Single(
                Evaluate(Board(Sensor(SensorKind.Fan, 2, null, values))), "sensors.fan.nct6775.fan2").Indicator!.Status);

    [Theory]
    [InlineData("input=1.0 min=1.0 max=1.4", HealthStatus.Ok)]
    [InlineData("input=0.999 min=1.0 max=1.4", HealthStatus.Warning)]
    [InlineData("input=1.4 min=1.0 max=1.4", HealthStatus.Ok)]
    [InlineData("input=1.401 min=1.0 max=1.4", HealthStatus.Warning)]
    [InlineData("input=0.9 lcrit=0.9 min=1.0 max=1.4 crit=1.5", HealthStatus.Critical)]
    [InlineData("input=1.5 lcrit=0.9 min=1.0 max=1.4 crit=1.5", HealthStatus.Critical)]
    [InlineData("input=1.2 lcrit=0.9 lcrit_alarm=1", HealthStatus.Critical)]
    [InlineData("input=1.2 min=1.0 max=1.4 lcrit=0 crit=0", HealthStatus.Ok)]
    [InlineData("input=-12 min=-13 max=-11", HealthStatus.Ok)]
    [InlineData("input=1001 min=1 max=2", HealthStatus.Unknown)]
    public void Voltage_UsesNormalAndCriticalLimits(string values, HealthStatus expected) =>
        Assert.Equal(
            expected,
            Single(
                Evaluate(Board(Sensor(SensorKind.Voltage, 0, "Vcore", values))),
                "sensors.voltage.nct6775.Vcore").Indicator!.Status);

    [Theory]
    [InlineData("input=? max=80")]
    [InlineData("max=80 max_alarm=0")]
    [InlineData("input=50 max=?")]
    [InlineData("input=50 max=80 crit=?")]
    [InlineData("input=50 max=80 crit=151")]
    [InlineData("input=50 max=100 crit=90")]
    [InlineData("input=50 max=80 crit=100 emergency=95")]
    [InlineData("input=50 max=80 max_alarm=?")]
    [InlineData("input=50 max=80 max_alarm=2")]
    [InlineData("input=50 max=80 fault=1")]
    public void InvalidData_IsUnknownNotOk(string values)
    {
        var reading = Single(Evaluate(Cpu(Temp(1, "Core 0", values))), "cpu.temperature.Core 0");

        Assert.Equal(new Indicator(HealthStatus.Unknown, UnknownReason.ReadFailed), reading.Indicator);
    }

    [Theory]
    [InlineData("input=50 max=80 crit=0", HealthStatus.Ok)]
    [InlineData("input=85 max=80 crit=0 crit_alarm=1", HealthStatus.Warning)]
    [InlineData("input=50 max=0 crit=100", HealthStatus.Ok)]
    [InlineData("input=50 max=0 crit=100 max_alarm=1", HealthStatus.Ok)]
    public void TemperatureLimitAtZero_IsNotConfigured(string values, HealthStatus expected) =>
        Assert.Equal(
            expected,
            Single(Evaluate(Cpu(Temp(1, "Core 0", values))), "cpu.temperature.Core 0").Indicator!.Status);

    [Fact]
    public void RealComputer_AmdAndRamSensorsWithoutLimits_AreNeverOkOrCritical()
    {
        // Datos reales de un Ryzen 7 3700X con dos módulos DDR4, leídos desde Ubuntu 24.04 (Linux 7.0).
        const string json = """
            {"value":[{"name":"k10temp","address":"pci0000:00/0000:00:18.3","sensors":[{"kind":"Temperature","channel":1,"label":"Tctl","values":{"input":{"value":40.625}}},{"kind":"Temperature","channel":3,"label":"Tccd1","values":{"input":{"value":38}}}]},{"name":"asus","address":"platform/eeepc-wmi","sensors":[]},{"name":"jc42","address":null,"sensors":[{"kind":"Temperature","channel":1,"label":null,"values":{"crit":{"value":0},"min_alarm":{"value":0},"input":{"value":37.75},"crit_alarm":{"value":1},"min":{"value":0},"max_alarm":{"value":1},"max":{"value":0}}}]},{"name":"jc42","address":null,"sensors":[{"kind":"Temperature","channel":1,"label":null,"values":{"crit":{"value":0},"min_alarm":{"value":0},"input":{"value":35.75},"crit_alarm":{"value":1},"min":{"value":0},"max_alarm":{"value":1},"max":{"value":0}}}]}]}
            """;
        var chips = PluginOutput.Parse<List<SensorChipInput>>(json)!.Value!;

        var readings = LinuxSensorEvaluator.Evaluate(chips, Now, "0.3.0", Config, _history);

        AssertOnlyInformation(Single(readings, "cpu.control.Tctl"));
        AssertOnlyInformation(Single(readings, "cpu.temperature.Tccd1"));
        Assert.Equal(UnknownReason.NotSupported, Single(readings, "cpu.temperature.read").Indicator!.Reason);
        // Los dos módulos tienen el mismo nombre y no tienen una dirección fiable: ninguno oculta al otro.
        Assert.Equal(37.75m, Single(readings, "sensors.temperature.jc42.temp1").Value);
        Assert.Equal(35.75m, Single(readings, "sensors.temperature.jc42.temp1 (2)").Value);
        Assert.Equal(4, readings.Count(r => r.Unit == "alarma con límites sin configurar"));
        Assert.DoesNotContain(readings, r => r.Indicator?.Status is HealthStatus.Critical or HealthStatus.Warning);
        Assert.Equal(UnknownReason.NotSupported, Single(readings, "sensors.read").Indicator!.Reason);
    }

    [Theory]
    [InlineData("input=85 max=80 crit=?", HealthStatus.Warning)]
    [InlineData("input=100 max=? crit=100", HealthStatus.Critical)]
    [InlineData("input=50 max=? crit_alarm=1", HealthStatus.Critical)]
    [InlineData("input=? max=80 max_alarm=1", HealthStatus.Warning)]
    [InlineData("input=95 max=100 crit=90", HealthStatus.Critical)]
    [InlineData("input=50 fault=1 crit_alarm=1", HealthStatus.Critical)]
    [InlineData("input=50 max=80 fault=1 max_alarm=1", HealthStatus.Unknown)]
    public void InvalidData_DoesNotHideOtherProblems(string values, HealthStatus expected) =>
        Assert.Equal(
            expected,
            Single(Evaluate(Cpu(Temp(1, "Core 0", values))), "cpu.temperature.Core 0").Indicator!.Status);

    [Theory]
    [InlineData(SensorKind.Voltage, "input=3.3")]
    [InlineData(SensorKind.Voltage, "input=3.3 min=0 max=0")]
    [InlineData(SensorKind.Voltage, "input=3.3 min=0 max=0 alarm=0")]
    [InlineData(SensorKind.Voltage, "input=3.3 min=0 max=0 crit_alarm=0")]
    [InlineData(SensorKind.Voltage, "input=3.3 lcrit=0 crit=0")]
    [InlineData(SensorKind.Fan, "input=0 min=0")]
    [InlineData(SensorKind.Fan, "input=900 min=0 alarm=0")]
    [InlineData(SensorKind.Temperature, "input=40 min=0 max=0")]
    [InlineData(SensorKind.Temperature, "input=40 max=0 max_alarm=0")]
    public void WithoutConfiguredLimits_OnlyShowsTheValue(SensorKind kind, string values)
    {
        var readings = Evaluate(Board(Sensor(kind, 1, "X", values)));

        AssertOnlyInformation(Assert.Single(readings, r => r.Metric.EndsWith(".X", StringComparison.Ordinal)));
        Assert.Equal(HealthStatus.Unknown, Summary(readings, "sensors").Status);
        Assert.Equal(UnknownReason.NotSupported, Single(readings, "sensors.read").Indicator!.Reason);
    }

    [Theory]
    [InlineData("alarm")]
    [InlineData("min_alarm")]
    [InlineData("max_alarm")]
    public void AlarmWithUnconfiguredLimits_IsShownWithoutChangingStatus(string alarm)
    {
        var readings = Evaluate(Board(Sensor(SensorKind.Voltage, 1, "X", $"input=3.3 min=0 max=0 {alarm}=1")));

        AssertOnlyInformation(Single(readings, "sensors.voltage.nct6775.X"));
        var shown = Single(readings, $"sensors.voltage.nct6775.X.{alarm}");
        AssertOnlyInformation(shown);
        Assert.Contains("límites sin configurar", shown.Unit);
    }

    [Theory]
    [InlineData("input=3.3 min=0 max=0 crit_alarm=1", HealthStatus.Critical)]
    [InlineData("input=3.3 min=0 max=0 lcrit_alarm=1", HealthStatus.Critical)]
    [InlineData("input=3.3 min=0 max=0 crit=4 alarm=1", HealthStatus.Warning)]
    [InlineData("input=3.3 min=0 max=? alarm=1", HealthStatus.Warning)]
    [InlineData("input=3.3 min=0 max=0 crit=4", HealthStatus.Ok)]
    [InlineData("input=3.3 min=3 max=3.6 crit=0 crit_alarm=1", HealthStatus.Ok)]
    public void UnconfiguredLimits_DoNotHideOtherLimitsOrCriticalAlarms(string values, HealthStatus expected) =>
        Assert.Equal(
            expected,
            Single(
                Evaluate(Board(Sensor(SensorKind.Voltage, 1, "X", values))),
                "sensors.voltage.nct6775.X").Indicator!.Status);

    [Fact]
    public void IntelCriticalAlarm_ExplainsThatItMayStayActive()
    {
        var intel = Single(
            Evaluate(Cpu(Temp(1, "Core 0", "input=50 crit=100 crit_alarm=1"))), "cpu.temperature.Core 0");
        Assert.Equal(50, intel.Value);
        Assert.Contains("crit_alarm", intel.Explanation);
        Assert.Contains("aunque baje la temperatura", intel.Explanation);

        var board = Single(
            Evaluate(Board(Temp(1, "X", "input=50 crit=100 crit_alarm=1"))), "sensors.temperature.nct6775.X");
        Assert.DoesNotContain("aunque baje la temperatura", board.Explanation);
    }

    [Fact]
    public void IntelCpu_IsIdentifiedByLabelNotByChannel()
    {
        var readings = Evaluate(Cpu(
            Temp(7, "Core 0", "input=50 crit=100"),
            Temp(1, "Core 12", "input=51 crit=100"),
            Temp(3, "Package id 0", "input=52 crit=100"),
            Temp(4, "Physical id 1", "input=53 crit=100"),
            Temp(2, "Otra", "input=54 crit=100")));

        Assert.Equal(
            [
                "cpu.temperature.Core 0", "cpu.temperature.Core 12", "cpu.temperature.Package id 0",
                "cpu.temperature.Physical id 1", "cpu.unidentified.Otra",
            ],
            readings.Where(r => r.Context.Component == "cpu").Select(r => r.Metric));
    }

    [Fact]
    public void AmdControlValue_IsNeverShownAsTemperature()
    {
        var readings = Evaluate(Amd(Temp(1, "Tctl", "input=70 crit=95")));

        Assert.Equal(HealthStatus.Ok, Single(readings, "cpu.control.Tctl").Indicator!.Status);
        Assert.Equal(UnknownReason.NotSupported, Single(readings, "cpu.temperature.read").Indicator!.Reason);
        Assert.DoesNotContain(readings, r => r.Metric == "cpu.temperature.Tctl");

        var critical = Evaluate(Amd(Temp(1, "Tctl", "input=95 crit=95")));
        Assert.Equal(HealthStatus.Critical, Summary(critical, "cpu").Status);
    }

    [Fact]
    public void AmdRealTemperatures_WithoutLimits_AreShownButNeverOk()
    {
        var readings = Evaluate(Amd(
            Temp(1, "Tctl", "input=70"), Temp(2, "Tdie", "input=43"), Temp(12, "Tccd10", "input=44")));

        AssertOnlyInformation(Single(readings, "cpu.control.Tctl"));
        AssertOnlyInformation(Single(readings, "cpu.temperature.Tdie"));
        AssertOnlyInformation(Single(readings, "cpu.temperature.Tccd10"));
        Assert.Equal(UnknownReason.NotSupported, Single(readings, "cpu.temperature.read").Indicator!.Reason);
        Assert.Equal(HealthStatus.Unknown, Summary(readings, "cpu").Status);
    }

    private const string Ryzen = "AMD Ryzen 7 3700X 8-Core Processor";

    private static readonly AtalayaConfig LinuxConfig = AtalayaConfig.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "atalaya.linux.json")), LinuxRules.RequiredMetrics);

    private IReadOnlyList<Reading> EvaluateWith(AtalayaConfig config, params SensorChipInput[] chips) =>
        LinuxSensorEvaluator.Evaluate(chips, Now, "0.3.0", config, _history);

    // Límites aprobados el 02/12/2026: el máximo de AMD para el 3700X es 95 °C.
    [Theory]
    [InlineData("84.875", HealthStatus.Ok)]
    [InlineData("85", HealthStatus.Warning)]
    [InlineData("95", HealthStatus.Critical)]
    public void ConfiguredCpuModel_UsesItsTemperatureLimits(string value, HealthStatus expected)
    {
        var readings = EvaluateWith(
            LinuxConfig, Amd(Temp(1, "Tctl", "input=99"), Temp(3, "Tccd1", $"input={value}")) with { CpuModel = Ryzen });

        Assert.Equal(expected, Single(readings, "cpu.temperature.Tccd1").Indicator!.Status);
        AssertOnlyInformation(Single(readings, "cpu.control.Tctl"));
        Assert.DoesNotContain(readings, r => r.Metric == "cpu.temperature.read");
        Assert.Equal(expected, Summary(readings, "cpu").Status);
    }

    [Fact]
    public void CpuModelWithoutLimits_ExplainsHowToAddThem()
    {
        var readings = EvaluateWith(LinuxConfig, Amd(Temp(3, "Tccd1", "input=40")) with { CpuModel = "Otra CPU" });

        var summary = Single(readings, "cpu.temperature.read");
        Assert.Equal(UnknownReason.NotSupported, summary.Indicator!.Reason);
        Assert.Contains("no hay límites para «Otra CPU»", summary.Explanation);
        Assert.Contains("modelThresholds", summary.Explanation);
    }

    [Fact]
    public void ChipAndConfiguredLimits_TheMostSevereWins()
    {
        var config = LinuxConfig with
        {
            ModelThresholds = new()
            {
                ["Intel X"] = new() { ["cpu.temperature"] = new(ThresholdOperator.AtLeast, 85, 95) },
            },
        };
        SensorChipInput Chip(string input) =>
            Cpu(Temp(1, "Package id 0", $"input={input} max=80 crit=100")) with { CpuModel = "Intel X" };

        Assert.Equal(
            HealthStatus.Warning,
            Single(EvaluateWith(config, Chip("82")), "cpu.temperature.Package id 0").Indicator!.Status);
        Assert.Equal(
            HealthStatus.Critical,
            Single(EvaluateWith(config, Chip("96")), "cpu.temperature.Package id 0").Indicator!.Status);
    }

    [Fact]
    public void UnrecognizedCpuSensor_IsShownButDoesNotCountAsCpuTemperature()
    {
        // Los AMD anteriores a Ryzen no tienen etiqueta y su valor es relativo.
        var readings = Evaluate(Amd(Temp(1, null, "input=40 max=70")), Cpu(Temp(1, "Tdie", "input=40 max=70")));

        Assert.Equal(HealthStatus.Ok, Single(readings, "cpu.unidentified.temp1").Indicator!.Status);
        Assert.Equal(HealthStatus.Ok, Single(readings, "cpu.unidentified.Tdie").Indicator!.Status);
        Assert.Equal(UnknownReason.ReadFailed, Single(readings, "cpu.temperature.read").Indicator!.Reason);
        Assert.Equal(HealthStatus.Unknown, Summary(readings, "cpu").Status);
    }

    [Fact]
    public void SeveralProcessors_AreKeptSeparate()
    {
        var readings = Evaluate(
            Cpu(Temp(2, "Core 0", "input=50 crit=100")),
            new SensorChipInput("coretemp", "platform/coretemp.1", [Temp(2, "Core 0", "input=100 crit=100")]));

        Assert.Equal(
            [HealthStatus.Ok, HealthStatus.Critical],
            readings.Where(r => r.Metric == "cpu.temperature.Core 0").Select(r => r.Indicator!.Status));
        Assert.Equal(2, readings.Select(r => r.Context.StableId).Where(id => id?.Contains("coretemp") == true)
            .Distinct().Count());
    }

    [Fact]
    public void EmptyAndRepeatedLabels_UseTheChipChannel()
    {
        var readings = Evaluate(Board(
            Temp(1, "AUX", "input=40 max=80"), Temp(2, "AUX", "input=41 max=80"), Temp(3, " ", "input=42 max=80"),
            Sensor(SensorKind.Voltage, 1, "AUX", "input=1 min=0.5 max=2")));

        Assert.Equal(
            [
                "sensors.temperature.nct6775.AUX (temp1)", "sensors.temperature.nct6775.AUX (temp2)",
                "sensors.temperature.nct6775.temp3", "sensors.voltage.nct6775.AUX",
            ],
            readings.Where(r => r.Context.Component == "sensors").Select(r => r.Metric));
    }

    [Theory]
    [InlineData("nvme")]
    [InlineData("drivetemp")]
    [InlineData("amdgpu")]
    [InlineData("radeon")]
    [InlineData("nouveau")]
    public void DiskAndGpuChips_AreLeftForTheirOwnReaders(string name)
    {
        var readings = Evaluate(
            new SensorChipInput(name, "pci0000:00/0000:00:01.0", [Temp(1, "X", "input=100 crit=90")]),
            new SensorChipInput(name, null, null));

        Assert.Equal(["cpu.temperature.read", "sensors.read"], readings.Select(r => r.Metric));
    }

    [Fact]
    public void CA01_UnreadableList_IsFailureButEmptyListIsNot()
    {
        var failed = LinuxSensorEvaluator.Evaluate(null, Now, "0.3.0", Config, _history);
        Assert.Equal(["cpu.temperature.read", "sensors.read"], failed.Select(r => r.Metric));
        Assert.All(failed, r => Assert.Equal(UnknownReason.ReadFailed, r.Indicator!.Reason));

        var empty = Evaluate();
        // Casi todas las CPU tienen un sensor: si no aparece ninguno, puede que falte el controlador.
        Assert.Equal(UnknownReason.ReadFailed, Single(empty, "cpu.temperature.read").Indicator!.Reason);
        Assert.Equal(UnknownReason.NotSupported, Single(empty, "sensors.read").Indicator!.Reason);
    }

    [Fact]
    public void UnreadableChip_IsFailureEvenIfOthersWork()
    {
        var readings = Evaluate(
            Cpu(Temp(1, "Core 0", "input=50 crit=100")),
            new SensorChipInput("coretemp", "platform/coretemp.1", null),
            Board(Temp(1, "X", "input=40 max=80")),
            new SensorChipInput(null, BoardAddress, []));

        Assert.Equal(UnknownReason.ReadFailed, Single(readings, "cpu.temperature.read").Indicator!.Reason);
        Assert.Equal(UnknownReason.ReadFailed, Single(readings, "sensors.read").Indicator!.Reason);
        Assert.Equal(HealthStatus.Unknown, Summary(readings, "cpu").Status);
        Assert.Equal(HealthStatus.Unknown, Summary(readings, "sensors").Status);
    }

    [Fact]
    public void SameNameWithoutAddress_IsNumberedInsteadOfHidden()
    {
        var readings = Evaluate(
            new SensorChipInput("usb", null, [Temp(1, "X", "input=40 max=80")]),
            new SensorChipInput("usb", null, [Temp(1, "X", "input=100 max=80 crit=90")]),
            new SensorChipInput("usb", null, [Temp(1, "X", "input=?")]));

        Assert.Equal(HealthStatus.Ok, Single(readings, "sensors.temperature.usb.X").Indicator!.Status);
        Assert.Equal(HealthStatus.Critical, Single(readings, "sensors.temperature.usb.X (2)").Indicator!.Status);
        Assert.Equal(HealthStatus.Unknown, Single(readings, "sensors.temperature.usb.X (3)").Indicator!.Status);
        Assert.All(readings.Where(r => r.Metric.Contains(".usb.")), r => Assert.Null(r.Context.StableId));
    }

    [Fact]
    public void SameKey_KeepsTheMostSevereReading()
    {
        var readings = Evaluate(
            Board(Temp(1, "X", "input=40 max=80")),
            Board(Temp(1, "X", "input=100 max=80 crit=90")),
            Board(Temp(1, "X", "input=?")));

        Assert.Equal(HealthStatus.Critical, Single(readings, "sensors.temperature.nct6775.X").Indicator!.Status);
    }

    [Fact]
    public void MissingSensor_IsUnknownEvenAfterRestartAndUntilItExpires()
    {
        var core0 = Temp(1, "Core 0", "input=50 crit=100");
        var core1 = Temp(2, "Core 1", "input=50 crit=100");
        Evaluate(Cpu(core0, core1));

        _history.Dispose();
        _history = Open();
        for (var day = 1; day <= Config.HistoryDays; day += 40)
        {
            var missing = Single(EvaluateAt(day, Cpu(core0)), "cpu.temperature.Core 1");
            Assert.Equal(UnknownReason.ReadFailed, missing.Indicator!.Reason);
            Assert.Equal($"hwmon:coretemp:{CpuAddress}", missing.Context.StableId);
        }

        Assert.DoesNotContain(
            EvaluateAt(Config.HistoryDays + 1, Cpu(core0)), r => r.Metric == "cpu.temperature.Core 1");
    }

    [Fact]
    public void SensorThatComesBack_IsEvaluatedAgain()
    {
        var core = Temp(1, "Core 0", "input=50 crit=100");
        Evaluate(Cpu(core));
        Assert.Equal(
            HealthStatus.Unknown, Single(Evaluate(), "cpu.temperature.Core 0").Indicator!.Status);

        // El canal puede cambiar; la identidad depende de la etiqueta.
        var back = Evaluate(Cpu(core with { Channel = 9 }));
        Assert.Equal(HealthStatus.Ok, Single(back, "cpu.temperature.Core 0").Indicator!.Status);
    }

    [Fact]
    public void SensorThatLosesItsLimits_IsUnknownInsteadOfInformational()
    {
        Evaluate(Cpu(Temp(1, "Core 0", "input=50 crit=100")));

        var reading = Single(Evaluate(Cpu(Temp(1, "Core 0", "input=50"))), "cpu.temperature.Core 0");

        Assert.Equal(UnknownReason.ReadFailed, reading.Indicator!.Reason);
    }

    [Fact]
    public void SensorWithoutReliableAddress_IsNotComparedWithEarlierReadings()
    {
        Evaluate(new SensorChipInput("usb", null, [Temp(1, "X", "input=40 max=80")]));

        Assert.DoesNotContain(Evaluate(), r => r.Metric == "sensors.temperature.usb.X");
    }

    [Fact]
    public void Input_SurvivesTheTripBetweenProcesses()
    {
        var chip = Cpu(Temp(1, "Core 0", "input=50.5 crit=?"));
        var json = PluginOutput.ToJson(new List<SensorChipInput> { chip, new(null, null, null) });

        var parsed = PluginOutput.Parse<List<SensorChipInput>>(json)!.Value!;

        Assert.Equal(new SensorChipInput(null, null, null), parsed[1]);
        var sensor = Assert.Single(parsed[0].Sensors!);
        Assert.Equal((SensorKind.Temperature, 1, "Core 0"), (sensor.Kind, sensor.Channel, sensor.Label));
        Assert.Equal(50.5m, sensor.Values["input"].Value);
        Assert.Equal(SourceValue.Failed, sensor.Values["crit"]);
    }
}
