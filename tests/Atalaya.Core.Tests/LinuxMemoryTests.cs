using Atalaya.Core;

namespace Atalaya.Tests;

public sealed class LinuxMemoryTests : IDisposable
{
    private const string Boot = "arranque-1";

    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly AtalayaConfig Config = AtalayaConfig.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "atalaya.linux.json")), LinuxRules.RequiredMetrics);

    private static readonly SmbiosMemoryInput TwoModulesWithEcc =
        new([new("P0 CHANNEL A/DIMM_A1", 16), new("P0 CHANNEL B/DIMM_B1", 16)], true);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");
    private HistoryStore _history;

    public LinuxMemoryTests()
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

    private static EdacDimmInput Dimm(string name, string? label, int ce = 0, int ue = 0) =>
        new(name, label, $"channel {name[^1]} slot 0", ce, ue);

    /// <summary>Si no se indican, los totales son la suma de los módulos y de los errores sin ubicación.</summary>
    private static EdacControllerInput Controller(
        int index,
        IReadOnlyList<EdacDimmInput>? dimms,
        int ceNoInfo = 0,
        int ueNoInfo = 0,
        int? ce = null,
        int? ue = null,
        int seconds = 1000) => new(
        index, seconds,
        ce ?? (dimms ?? []).Sum(d => (int)(d.Corrected.Value ?? 0)) + ceNoInfo,
        ue ?? (dimms ?? []).Sum(d => (int)(d.Uncorrected.Value ?? 0)) + ueNoInfo,
        ceNoInfo, ueNoInfo, dimms);

    private static EdacInput Edac(params EdacControllerInput[] controllers) => new(Boot, controllers);

    private static EdacInput TwoDimms(int ceA = 0, int ueA = 0, int ceB = 0, int ueB = 0, int seconds = 1000) =>
        Edac(Controller(0, [Dimm("dimm0", "DIMM_A1", ceA, ueA), Dimm("dimm1", "DIMM_B1", ceB, ueB)], seconds: seconds));

    private IReadOnlyList<Reading> Evaluate(
        double hours, EdacInput? edac, SmbiosMemoryInput? smbios = null) =>
        LinuxMemoryEvaluator.Evaluate(
            edac, smbios ?? TwoModulesWithEcc, Now.AddHours(hours), "0.3.0", Config, _history);

    private static Reading Single(IEnumerable<Reading> readings, string metric) =>
        Assert.Single(readings, r => r.Metric == metric);

    private static HealthStatus? Status(IEnumerable<Reading> readings, string metric) =>
        Single(readings, metric).Indicator?.Status;

    private static HealthStatus Memory(IEnumerable<Reading> readings) =>
        Rollup.Component([.. readings.Select(r => r.Indicator).OfType<Indicator>()]).Status;

    private void RegisterTest(double daysAgo, MemoryTestOutcome outcome) =>
        Assert.True(ManualMemoryTest.Register(_history, Now.AddDays(-daysAgo), outcome, Now));

    [Fact]
    public void WithoutErrors_ButWithoutTest_IsUnknownNotOk()
    {
        var readings = Evaluate(0, TwoDimms());

        Assert.Equal(HealthStatus.Ok, Status(readings, "memory.ue.DIMM_A1"));
        Assert.Equal(HealthStatus.Ok, Status(readings, "memory.ce_24h.DIMM_B1"));
        Assert.Equal(UnknownReason.MemoryTestMissing, Single(readings, "memory.test.failed").Indicator!.Reason);
        Assert.Equal(HealthStatus.Unknown, Memory(readings));
    }

    [Fact]
    public void ManualCleanTest_AllowsOk_AndSaysItWasManual()
    {
        RegisterTest(1, MemoryTestOutcome.Passed);

        var readings = Evaluate(0, TwoDimms());

        Assert.Equal(HealthStatus.Ok, Memory(readings));
        var test = Single(readings, "memory.test.failed");
        Assert.Equal(ManualMemoryTest.Source, test.Context.DataSource);
        Assert.Equal(1, Single(readings, "memory.test.age_days").Value);
    }

    [Fact]
    public void ManualTest_RejectsFutureDatesAndInconclusiveResults()
    {
        Assert.False(ManualMemoryTest.Register(_history, Now.AddMinutes(1), MemoryTestOutcome.Passed, Now));
        Assert.False(ManualMemoryTest.Register(_history, Now, MemoryTestOutcome.Inconclusive, Now));
        Assert.False(ManualMemoryTest.Register(_history, Now, (MemoryTestOutcome)99, Now));

        Assert.Equal(
            UnknownReason.MemoryTestMissing, Single(Evaluate(0, TwoDimms()), "memory.test.failed").Indicator!.Reason);
    }

    [Fact]
    public void ManualTestWithErrors_DoesNotExpire_UntilALaterCleanTest()
    {
        RegisterTest(200, MemoryTestOutcome.Failed);
        _history.DeleteBefore(Now.AddDays(-Config.HistoryDays));
        Assert.Equal(HealthStatus.Critical, Status(Evaluate(0, TwoDimms()), "memory.test.failed"));

        RegisterTest(1, MemoryTestOutcome.Passed);
        Assert.Equal(HealthStatus.Ok, Status(Evaluate(0, TwoDimms()), "memory.test.failed"));
    }

    [Fact]
    public void ManualCleanTest_Expires()
    {
        RegisterTest(Config.MemoryTestValidDays + 1, MemoryTestOutcome.Passed);

        Assert.Equal(
            UnknownReason.MemoryTestExpired, Single(Evaluate(0, TwoDimms()), "memory.test.failed").Indicator!.Reason);
    }

    [Fact]
    public void Uncorrected_IsCriticalForTheAlertWindow_EvenAfterRebootAndRestart()
    {
        Evaluate(0, TwoDimms());
        var critical = Single(Evaluate(1, TwoDimms(ueA: 1)), "memory.ue.DIMM_A1");
        Assert.Equal((HealthStatus.Critical, 1m), (critical.Indicator!.Status, critical.Value));
        Assert.Contains("Memtest86+", critical.Explanation);
        Assert.Equal(HealthStatus.Ok, Status(Evaluate(1, TwoDimms(ueA: 1)), "memory.ue.DIMM_B1"));

        _history.Dispose();
        _history = Open();
        Assert.Equal(
            HealthStatus.Critical, Status(Evaluate(2, TwoDimms() with { BootId = "arranque-2" }), "memory.ue.DIMM_A1"));

        var hours = TimeSpan.FromDays(Config.AlertWindowDays).TotalHours;
        Assert.Equal(HealthStatus.Critical, Status(Evaluate(hours + 1, TwoDimms() with { BootId = "arranque-2" }), "memory.ue.DIMM_A1"));
        Assert.Equal(HealthStatus.Ok, Status(Evaluate(hours + 2, TwoDimms() with { BootId = "arranque-2" }), "memory.ue.DIMM_A1"));
    }

    [Fact]
    public void FirstReading_CountsErrorsThatAlreadyHappened()
    {
        var reading = Single(Evaluate(0, TwoDimms(ueA: 2)), "memory.ue.DIMM_A1");

        Assert.Equal((HealthStatus.Critical, 2m), (reading.Indicator!.Status, reading.Value));
    }

    [Theory]
    [InlineData(9, HealthStatus.Ok)]
    [InlineData(10, HealthStatus.Warning)]
    public void CorrectedErrors_UseTheLimitIn24Hours(int errors, HealthStatus expected)
    {
        Evaluate(0, TwoDimms());
        Evaluate(1, TwoDimms(ceB: errors - 1));

        var reading = Single(Evaluate(24, TwoDimms(ceB: errors)), "memory.ce_24h.DIMM_B1");

        Assert.Equal((expected, (decimal)errors), (reading.Indicator!.Status, reading.Value));
    }

    [Fact]
    public void CorrectedErrors_MoreThan24HoursApart_AreNotAddedTogether()
    {
        Evaluate(0, TwoDimms());
        Evaluate(1, TwoDimms(ceA: 9));

        var reading = Single(Evaluate(25.1, TwoDimms(ceA: 18)), "memory.ce_24h.DIMM_A1");

        Assert.Equal((HealthStatus.Ok, 9m), (reading.Indicator!.Status, reading.Value));
    }

    [Fact]
    public void CorrectedWarning_LastsForTheAlertWindow()
    {
        Evaluate(0, TwoDimms());
        Evaluate(1, TwoDimms(ceA: 10));
        var hours = TimeSpan.FromDays(Config.AlertWindowDays).TotalHours;

        Assert.Equal(HealthStatus.Warning, Status(Evaluate(hours + 1, TwoDimms(ceA: 10)), "memory.ce_24h.DIMM_A1"));
        Assert.Equal(HealthStatus.Ok, Status(Evaluate(hours + 2, TwoDimms(ceA: 10)), "memory.ce_24h.DIMM_A1"));
    }

    [Fact]
    public void ResetCounters_AreDetectedEvenIfTheNewValueIsHigher()
    {
        Evaluate(0, TwoDimms(ceA: 8, seconds: 1000));

        // Alguien reinició los contadores y después hubo 9 errores.
        var reading = Single(Evaluate(1, TwoDimms(ceA: 9, seconds: 10)), "memory.ce_24h.DIMM_A1");

        Assert.Equal((HealthStatus.Warning, 17m), (reading.Indicator!.Status, reading.Value));
    }

    [Fact]
    public void LowerCounterOrNewBoot_CountsTheCurrentValueAsNew()
    {
        Evaluate(0, TwoDimms(ceA: 8));
        Assert.Equal(11m, Single(Evaluate(1, TwoDimms(ceA: 3, seconds: 2000)), "memory.ce_24h.DIMM_A1").Value);
        Assert.Equal(
            13m,
            Single(Evaluate(2, TwoDimms(ceA: 2, seconds: 3000) with { BootId = "arranque-2" }), "memory.ce_24h.DIMM_A1")
                .Value);
    }

    [Fact]
    public void LongPause_CountsEverythingInTheNextReading()
    {
        Evaluate(0, TwoDimms());

        Assert.Equal(
            HealthStatus.Warning, Status(Evaluate(72, TwoDimms(ceA: 10, seconds: 260_000)), "memory.ce_24h.DIMM_A1"));
    }

    [Fact]
    public void ErrorsWithoutLocation_HaveTheirOwnAlert_AndAreNotCountedTwice()
    {
        var located = Evaluate(0, Edac(Controller(0, [Dimm("dimm0", "DIMM_A1", ue: 1)])));
        Assert.Equal(HealthStatus.Critical, Status(located, "memory.ue.DIMM_A1"));
        Assert.Equal(HealthStatus.Ok, Status(located, "memory.ue.mc0 sin ubicación"));

        var noInfo = Evaluate(1, Edac(Controller(0, [Dimm("dimm0", "DIMM_A1", ue: 1)], ueNoInfo: 1)));
        Assert.Equal(HealthStatus.Critical, Status(noInfo, "memory.ue.mc0 sin ubicación"));
        Assert.Equal(1m, Single(noInfo, "memory.ue.DIMM_A1").Value);
    }

    [Fact]
    public void ControllerTotal_WithoutExplanation_IsAnErrorWithoutLocation()
    {
        var readings = Evaluate(0, Edac(Controller(0, [Dimm("dimm0", "DIMM_A1")], ce: 12)));

        var reading = Single(readings, "memory.ce_24h.mc0 sin ubicación");
        Assert.Equal((HealthStatus.Warning, 12m), (reading.Indicator!.Status, reading.Value));
        Assert.Equal(HealthStatus.Ok, Status(readings, "memory.ce_24h.DIMM_A1"));
    }

    [Fact]
    public void UnreadableModuleList_StillUsesTheControllerTotals()
    {
        var readings = Evaluate(0, Edac(Controller(0, null, ue: 1)));

        Assert.Equal(HealthStatus.Critical, Status(readings, "memory.ue.mc0 sin ubicación"));
        Assert.Equal(UnknownReason.ReadFailed, Single(readings, "memory.edac.read").Indicator!.Reason);
    }

    [Fact]
    public void LogicalLabels_AreShownAsUnknownPhysicalLocations()
    {
        var readings = Evaluate(0, Edac(
            Controller(0,
            [
                Dimm("dimm0", "mc#0csrow#0channel#0"),
                Dimm("dimm1", "CPU_SrcID#0_MC#0_Chan#1_DIMM#0"),
                Dimm("dimm2", " "),
                Dimm("dimm3", null) with { Location = null },
                Dimm("rank4", "A1"),
                Dimm("rank5", "A1"),
            ])));

        Assert.Equal(
            [
                "memory.ue.mc0 channel 0 slot 0 (ubicación física desconocida)",
                "memory.ue.mc0 channel 1 slot 0 (ubicación física desconocida)",
                "memory.ue.mc0 channel 2 slot 0 (ubicación física desconocida)",
                "memory.ue.mc0 dimm3 (ubicación física desconocida)",
                "memory.ue.A1 (rank4)",
                "memory.ue.A1 (rank5)",
                "memory.ue.mc0 sin ubicación",
            ],
            readings.Where(r => r.Metric.StartsWith("memory.ue.", StringComparison.Ordinal)).Select(r => r.Metric));
    }

    [Fact]
    public void UnreadableCounter_IsUnknown_ButDoesNotHideOthersOrEarlierErrors()
    {
        Evaluate(0, TwoDimms(ueA: 1));
        var failed = Edac(Controller(
            0, [Dimm("dimm0", "DIMM_A1") with { Uncorrected = SourceValue.Failed }, Dimm("dimm1", "DIMM_B1", ue: 1)],
            ue: 2));

        var readings = Evaluate(1, failed);

        Assert.Equal(HealthStatus.Critical, Status(readings, "memory.ue.DIMM_A1"));
        Assert.Equal(HealthStatus.Critical, Status(readings, "memory.ue.DIMM_B1"));

        var clean = Evaluate(2, Edac(Controller(
            0, [Dimm("dimm0", "DIMM_A1") with { Corrected = -1 }, Dimm("dimm1", "DIMM_B1")])));
        Assert.Equal(UnknownReason.ReadFailed, Single(clean, "memory.ce_24h.DIMM_A1").Indicator!.Reason);
    }

    [Fact]
    public void MissingModuleOrController_IsUnknownEvenAfterRestart()
    {
        Evaluate(0, TwoDimms());
        _history.Dispose();
        _history = Open();

        var readings = Evaluate(1, Edac(Controller(0, [Dimm("dimm0", "DIMM_A1")])));
        Assert.Equal(UnknownReason.ReadFailed, Single(readings, "memory.ue.DIMM_B1").Indicator!.Reason);

        var noController = Evaluate(2, Edac());
        Assert.Equal(UnknownReason.ReadFailed, Single(noController, "memory.ue.mc0 sin ubicación").Indicator!.Reason);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void WithoutEdac_EccOrUnknownEcc_IsFailure(bool? hasEcc)
    {
        foreach (var edac in new[] { Edac(), new EdacInput(Boot, null), null })
        {
            var readings = Evaluate(0, edac, TwoModulesWithEcc with { HasEcc = hasEcc });
            Assert.Equal(UnknownReason.ReadFailed, Single(readings, "memory.edac.read").Indicator!.Reason);
        }
    }

    [Fact]
    public void WithoutEcc_SaysThereIsNoRealTimeDetection()
    {
        var readings = Evaluate(0, Edac(), TwoModulesWithEcc with { HasEcc = false });

        Assert.Equal(UnknownReason.NotSupported, Single(readings, "memory.ecc_errors").Indicator!.Reason);
        Assert.DoesNotContain(readings, r => r.Metric == "memory.edac.read");

        RegisterTest(1, MemoryTestOutcome.Passed);
        Assert.Equal(HealthStatus.Ok, Memory(Evaluate(1, Edac(), TwoModulesWithEcc with { HasEcc = false })));
    }

    [Fact]
    public void UnreadableSmbios_IsUnknownNotOk()
    {
        RegisterTest(1, MemoryTestOutcome.Passed);

        foreach (var smbios in new SmbiosMemoryInput?[] { new(null, null), null })
        {
            var readings = LinuxMemoryEvaluator.Evaluate(TwoDimms(), smbios, Now, "0.3.0", Config, _history);
            Assert.Equal(UnknownReason.ReadFailed, Single(readings, "memory.missing_modules").Indicator!.Reason);
            Assert.Equal(HealthStatus.Unknown, Memory(readings));
        }
    }

    [Fact]
    public void MissingModuleInSmbios_IsWarning()
    {
        Evaluate(0, TwoDimms());

        var readings = Evaluate(1, TwoDimms(), TwoModulesWithEcc with { Modules = [new("P0 CHANNEL A/DIMM_A1", 16)] });

        Assert.Equal(HealthStatus.Warning, Status(readings, "memory.missing_modules"));
    }

    [Fact]
    public void TwoFailingModules_HaveDifferentAlertKeys()
    {
        var readings = Evaluate(0, TwoDimms(ueA: 1, ueB: 1));

        var keys = readings.Where(r => r.Indicator?.Status == HealthStatus.Critical).Select(r => r.Key).ToList();
        Assert.Equal(2, keys.Distinct().Count());
    }

    [Fact]
    public void Input_SurvivesTheTripBetweenProcesses()
    {
        var edac = new EdacInput(Boot, [Controller(0, [Dimm("dimm0", null) with { Corrected = SourceValue.Failed }])]);

        Assert.Equal(
            PluginOutput.ToJson(edac), PluginOutput.ToJson(PluginOutput.Parse<EdacInput>(PluginOutput.ToJson(edac))!.Value));
        Assert.Equal(
            TwoModulesWithEcc.Modules,
            PluginOutput.Parse<SmbiosMemoryInput>(PluginOutput.ToJson(TwoModulesWithEcc))!.Value!.Modules);
    }
}
