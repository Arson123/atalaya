using Atalaya.Core;

namespace Atalaya.Tests;

public class MemoryAndCpuTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly AtalayaConfig Config = AtalayaConfig.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "atalaya.json")));

    private static readonly MemoryModule[] TwoModules = [new("DIMM_A", 16), new("DIMM_B", 16)];

    private static readonly MemoryInput Healthy = new(
        Modules: TwoModules, Baseline: TwoModules, HasEcc: false, Tests: [Passed(1)], Crashes: [], WheaEvents: []);

    private static DateTimeOffset DaysAgo(double days) => Now.AddDays(-days);

    private static MemoryTest Passed(double daysAgo) => new(DaysAgo(daysAgo), MemoryTestOutcome.Passed);

    private static MemoryTest Failed(double daysAgo) => new(DaysAgo(daysAgo), MemoryTestOutcome.Failed);

    private static MemoryTest Inconclusive(double daysAgo) => new(DaysAgo(daysAgo), MemoryTestOutcome.Inconclusive);

    private static WheaEvent[] Burst(int id, int count, double daysAgo, int minutesApart = 1) =>
        [.. Enumerable.Range(0, count).Select(i => new WheaEvent(DaysAgo(daysAgo).AddMinutes(i * minutesApart), id))];

    private static Dictionary<string, Reading> Memory(MemoryInput input) =>
        MemoryEvaluator.Evaluate(input, Now, "0.1.0", Config).ToDictionary(r => r.Metric);

    private static Dictionary<string, Reading> Cpu(IReadOnlyList<WheaEvent>? events) =>
        CpuEvaluator.Evaluate(events, [], Now, "0.1.0", Config).ToDictionary(r => r.Metric);

    private const string FirmwareLimitMetric = "cpu.firmware_limit.count_1h";

    private static Reading FirmwareLimit(IReadOnlyList<DateTimeOffset>? limits, AtalayaConfig? config = null) =>
        CpuEvaluator.Evaluate([], limits, Now, "0.1.0", config ?? Config).Single(r => r.Metric == FirmwareLimitMetric);

    // Windows escribe un evento 37 por cada procesador lógico: 16 a la vez en un procesador de 16 hilos.
    private static DateTimeOffset[] Episodes(params double[] minutesAgo) =>
    [
        .. minutesAgo.SelectMany(m => Enumerable.Range(0, 16).Select(i => Now.AddMinutes(-m).AddMilliseconds(i * 10))),
    ];

    private static HealthStatus Status(Dictionary<string, Reading> readings) =>
        Rollup.Component([.. readings.Values.Select(r => r.Indicator).OfType<Indicator>()]).Status;

    private static void AssertUnknown(UnknownReason reason, Reading reading) =>
        Assert.Equal(new Indicator(HealthStatus.Unknown, reason), reading.Indicator);

    [Theory]
    [InlineData(1101, MemoryTestOutcome.Passed)]
    [InlineData(1201, MemoryTestOutcome.Passed)]
    [InlineData(1102, MemoryTestOutcome.Failed)]
    [InlineData(1202, MemoryTestOutcome.Failed)]
    [InlineData(1103, MemoryTestOutcome.Inconclusive)]
    [InlineData(1104, MemoryTestOutcome.Inconclusive)]
    [InlineData(2001, null)]
    public void WindowsMemoryTestEvents_AreMapped(int eventId, MemoryTestOutcome? expected) =>
        Assert.Equal(expected, MemoryTest.OutcomeFor(eventId));

    [Fact]
    public void NonEccMemory_WithRecentCleanTest_IsOkWithVisibleLimitation()
    {
        var readings = Memory(Healthy);

        Assert.Equal(HealthStatus.Ok, Status(readings));
        AssertUnknown(UnknownReason.NotSupported, readings["whea.47.count_1h"]);
        Assert.Equal(16, readings["memory.module.DIMM_A.gb"].Value);
        Assert.Null(readings["memory.module.DIMM_A.gb"].Indicator);
    }

    [Fact]
    public void MemoryTest_FollowsApprovedRules()
    {
        Reading Test(params MemoryTest[] tests) => Memory(Healthy with { Tests = tests })["memory.test.failed"];

        AssertUnknown(UnknownReason.MemoryTestMissing, Test());
        AssertUnknown(UnknownReason.MemoryTestMissing, Test(Inconclusive(1)));
        AssertUnknown(UnknownReason.MemoryTestExpired, Test(Passed(91)));
        AssertUnknown(UnknownReason.MemoryTestMissing, Test(Passed(-1)));
        Assert.Equal(HealthStatus.Ok, Test(Passed(90)).Indicator!.Status);
        Assert.Equal(HealthStatus.Ok, Test(Failed(5), Passed(4), Inconclusive(1)).Indicator!.Status);
        Assert.Equal(HealthStatus.Critical, Test(Passed(5), Failed(4), Inconclusive(1)).Indicator!.Status);
        Assert.Equal(HealthStatus.Critical, Test(Failed(400)).Indicator!.Status);
    }

    [Fact]
    public void Crashes_NeedTwoInsideWindowWithoutLaterCleanTest()
    {
        HealthStatus Crashes(MemoryTest[] tests, params double[] daysAgo) =>
            Memory(Healthy with { Tests = tests, Crashes = [.. daysAgo.Select(DaysAgo)] })
                ["memory.crashes"].Indicator!.Status;

        Assert.Equal(HealthStatus.Ok, Crashes([], 5));
        Assert.Equal(HealthStatus.Ok, Crashes([], 91, 5));
        Assert.Equal(HealthStatus.Warning, Crashes([], 90, 5));
        Assert.Equal(HealthStatus.Ok, Crashes([Passed(4)], 10, 5));
        Assert.Equal(HealthStatus.Warning, Crashes([Failed(4)], 10, 5));
        // Un pantallazo posterior a la prueba vuelve a tener en cuenta los anteriores.
        Assert.Equal(HealthStatus.Warning, Crashes([Passed(7)], 10, 5));
    }

    [Fact]
    public void Crashes_WithUnreadableTests_StillWarnAndRecommendTestWithoutBlamingRam()
    {
        var readings = Memory(Healthy with { Tests = null, Crashes = [DaysAgo(2), DaysAgo(1)] });

        AssertUnknown(UnknownReason.ReadFailed, readings["memory.test.failed"]);
        Assert.Equal(HealthStatus.Warning, readings["memory.crashes"].Indicator!.Status);
        Assert.Contains("mdsched.exe", readings["memory.crashes"].Explanation);
        Assert.Contains("no demuestran", readings["memory.crashes"].Explanation);
    }

    [Fact]
    public void MissingModuleOrCapacity_IsWarning()
    {
        var missing = Memory(Healthy with { Modules = [TwoModules[0]] });
        Assert.Equal(1, missing["memory.missing_modules"].Value);
        Assert.Equal(16, missing["memory.missing_gb"].Value);
        Assert.Equal(HealthStatus.Warning, Status(missing));

        var smaller = Memory(Healthy with { Modules = [TwoModules[0], new("DIMM_B", 8)] });
        Assert.Equal(HealthStatus.Ok, smaller["memory.missing_modules"].Indicator!.Status);
        Assert.Equal(HealthStatus.Warning, smaller["memory.missing_gb"].Indicator!.Status);

        var upgraded = Memory(Healthy with { Modules = [.. TwoModules, new("DIMM_C", 16)] });
        Assert.Equal(HealthStatus.Ok, Status(upgraded));
    }

    [Fact]
    public void FirstModuleReading_IsTheReference() =>
        Assert.Equal(HealthStatus.Ok, Status(Memory(Healthy with { Baseline = null })));

    [Fact]
    public void UnreadableMemorySources_AreUnknownNotZero()
    {
        var failed = new MemoryInput(null, TwoModules, null, null, null, null);
        var readings = Memory(failed);

        Assert.All(readings.Values, r => AssertUnknown(UnknownReason.ReadFailed, r));
        Assert.Equal(5, readings.Count);
        AssertUnknown(
            UnknownReason.ReadFailed, Memory(Healthy with { Modules = [] })["memory.missing_modules"]);
        AssertUnknown(
            UnknownReason.ReadFailed, Memory(Healthy with { HasEcc = null })["whea.47.count_1h"]);
    }

    [Fact]
    public void Whea47_DetectsBurstAndKeepsItForAlertWindow()
    {
        Reading Corrected(bool? ecc, WheaEvent[] events) =>
            Memory(Healthy with { HasEcc = ecc, WheaEvents = events })["whea.47.count_1h"];

        Assert.Equal(HealthStatus.Ok, Corrected(true, []).Indicator!.Status);
        Assert.Equal(HealthStatus.Ok, Corrected(true, Burst(47, 4, 1)).Indicator!.Status);
        Assert.Equal(HealthStatus.Ok, Corrected(true, Burst(47, 10, 1, minutesApart: 30)).Indicator!.Status);
        Assert.Equal(HealthStatus.Warning, Corrected(true, Burst(47, 5, 29)).Indicator!.Status);
        Assert.Equal(HealthStatus.Ok, Corrected(true, Burst(47, 5, 31)).Indicator!.Status);
        // Si llegan eventos, se evalúan aunque SMBIOS indique que no hay ECC.
        Assert.Equal(HealthStatus.Warning, Corrected(false, Burst(47, 5, 1)).Indicator!.Status);
    }

    [Fact]
    public void Whea18_IsCriticalInCpu_RecommendsMemoryTest_AndNeverCountsAsMemoryData()
    {
        // Windows indica que el núcleo del procesador informa los eventos 18 y 19, y la memoria el 47.
        WheaEvent fatal = new(DaysAgo(1), 18);

        var cpu = Cpu([fatal])["whea.18.count"];
        Assert.Equal(HealthStatus.Critical, cpu.Indicator!.Status);
        Assert.Contains("mdsched.exe", cpu.Explanation);
        Assert.Equal(HealthStatus.Ok, Cpu([fatal with { Time = DaysAgo(31) }])["whea.18.count"].Indicator!.Status);
        Assert.Equal(HealthStatus.Ok, Cpu(Burst(47, 5, 1))["whea.19.count_1h"].Indicator!.Status);

        Assert.DoesNotContain("whea.18.count", Memory(Healthy with { WheaEvents = [fatal] }).Keys);
    }

    [Fact]
    public void FirmwareLimit_CountsEpisodesInOneHour()
    {
        Assert.Equal(HealthStatus.Ok, FirmwareLimit([]).Indicator!.Status);

        var two = FirmwareLimit(Episodes(50, 30));
        Assert.Equal((2m, HealthStatus.Ok), (two.Value, two.Indicator!.Status));

        var three = FirmwareLimit(Episodes(50, 30, 10));
        Assert.Equal((3m, HealthStatus.Warning), (three.Value, three.Indicator!.Status));
        Assert.Contains("calor, energía o configuración", three.Explanation);

        Assert.Equal(HealthStatus.Ok, FirmwareLimit(Episodes(150, 80, 10)).Indicator!.Status);
        // Como los WHEA 19, el aviso se mantiene durante alertWindowDays.
        Assert.Equal(HealthStatus.Warning, FirmwareLimit(Episodes(29 * 24 * 60, 29 * 24 * 60 - 5, 29 * 24 * 60 - 10)).Indicator!.Status);
        Assert.Equal(HealthStatus.Ok, FirmwareLimit(Episodes(31 * 24 * 60, 31 * 24 * 60 - 5, 31 * 24 * 60 - 10)).Indicator!.Status);
    }

    [Fact]
    public void FirmwareLimit_EventsLessThanAMinuteApartAreOneEpisode()
    {
        DateTimeOffset[] chained = [.. Enumerable.Range(0, 5).Select(i => Now.AddMinutes(-30).AddSeconds(i * 59))];

        Assert.Equal(1m, FirmwareLimit(chained).Value);
        Assert.Equal(2m, FirmwareLimit([Now.AddMinutes(-30), Now.AddMinutes(-29)]).Value);
    }

    [Fact]
    public void FirmwareLimit_UnreadableLog_IsUnknownWithoutHidingWhea()
    {
        AssertUnknown(UnknownReason.ReadFailed, FirmwareLimit(null));

        var readings = CpuEvaluator.Evaluate(Burst(18, 1, 1), null, Now, "0.1.0", Config).ToDictionary(r => r.Metric);
        Assert.Equal(HealthStatus.Critical, readings["whea.18.count"].Indicator!.Status);
        // Sin eventos no se puede afirmar que la CPU no se frenó por su cuenta.
        AssertUnknown(UnknownReason.NoReader, readings["cpu.throttling"]);
    }

    [Fact]
    public void FirmwareLimit_ConfigWithoutItsThreshold_UsesTheDefault()
    {
        var old = Config with
        {
            Thresholds = Config.Thresholds.Where(t => t.Key != FirmwareLimitMetric).ToDictionary(),
        };

        Assert.Equal(HealthStatus.Warning, FirmwareLimit(Episodes(50, 30, 10), old).Indicator!.Status);
        Assert.Equal(HealthStatus.Ok, FirmwareLimit(Episodes(50, 30), old).Indicator!.Status);
    }

    [Fact]
    public void Cpu_EvaluatesBurstsAndDeclaresMissingData()
    {
        var healthy = Cpu([.. Burst(17, 2, 1)]);

        Assert.Equal(HealthStatus.Ok, Status(healthy));
        Assert.Equal(2, healthy["whea.17.count"].Value);
        Assert.Null(healthy["whea.17.count"].Indicator);
        AssertUnknown(UnknownReason.NotSupported, healthy["cpu.temperature"]);
        AssertUnknown(UnknownReason.NoReader, healthy["cpu.throttling"]);

        Assert.Equal(HealthStatus.Ok, Cpu(Burst(19, 4, 1))["whea.19.count_1h"].Indicator!.Status);
        Assert.Equal(HealthStatus.Warning, Cpu(Burst(19, 5, 1))["whea.19.count_1h"].Indicator!.Status);
        Assert.Equal(HealthStatus.Unknown, Status(Cpu(null)));
    }
}
