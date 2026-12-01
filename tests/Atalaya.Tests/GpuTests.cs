using Atalaya.Core;
using Atalaya.Windows;

namespace Atalaya.Tests;

public sealed class GpuTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly AtalayaConfig Config = AtalayaConfig.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "atalaya.json")));

    private static readonly GpuInput WithEcc = new(
        Id: "GPU-PRUEBA", Model: "GPU-MODELO", TemperatureC: 60m, SlowdownC: 90m, ShutdownC: 100m, PowerWatts: 50m,
        CorrectedEcc: 0m, UncorrectedEcc: 0m, RetiredPages: 0m, RemappedRows: SourceValue.NotSupported,
        RemapPending: SourceValue.NotSupported, RemapFailed: SourceValue.NotSupported, ClockReasons: 1m);

    private static readonly GpuInput WithoutEcc = WithEcc with
    {
        CorrectedEcc = SourceValue.NotSupported,
        UncorrectedEcc = SourceValue.NotSupported,
        RetiredPages = SourceValue.NotSupported,
    };

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}.db");
    private readonly HistoryStore _history;

    public GpuTests() => _history = new HistoryStore(_path);

    public void Dispose()
    {
        _history.Dispose();
        File.Delete(_path);
    }

    private Dictionary<string, Reading> Evaluate(GpuInput gpu, int days = 0) =>
        GpuEvaluator.Evaluate([gpu], 0, Now.AddDays(days), "0.1.0", Config, _history).ToDictionary(r => r.Metric);

    private static HealthSummary Summary(IEnumerable<Reading> readings) =>
        Rollup.Component([.. readings.Select(r => r.Indicator).OfType<Indicator>()]);

    private static void AssertUnknown(UnknownReason reason, Reading reading) =>
        Assert.Equal(new Indicator(HealthStatus.Unknown, reason), reading.Indicator);

    [Fact]
    public void CA01_FailedRead_IsUnknown_AndNoGpuHasNoReadings()
    {
        AssertUnknown(
            UnknownReason.ReadFailed,
            Assert.Single(GpuEvaluator.Evaluate(null, 0, Now, "0.1.0", Config, _history)));
        Assert.Empty(GpuEvaluator.Evaluate([], 0, Now, "0.1.0", Config, _history));
    }

    [Fact]
    public void CA01_NvmlNotSupported_IsUnknownButDoesNotBlockOk()
    {
        var readings = Evaluate(WithoutEcc);

        foreach (var metric in new[]
        {
            "gpu.ecc.dbe", "gpu.ecc.sbe.growth", "gpu.retired_pages.growth", "gpu.remapped_rows.growth",
            "gpu.remap_pending", "gpu.remap_failed",
        })
        {
            AssertUnknown(UnknownReason.NotSupported, readings[metric]);
        }

        Assert.Equal(new HealthSummary(HealthStatus.Ok, Read: 1, Expected: 7, AffectsParent: true), Summary(readings.Values));
        Assert.Equal(50, readings["gpu.power_watts"].Value);
        Assert.Equal(1, readings["gpu.clock_reasons"].Value);
    }

    [Fact]
    public void FailedValues_AreUnknownNotZero()
    {
        var failed = SourceValue.Failed;
        var readings = Evaluate(new(
            "GPU-PRUEBA", null, failed, failed, failed, failed, failed, failed, failed, failed, failed, failed, failed));

        Assert.Equal(9, readings.Count);
        Assert.All(readings.Values, r => AssertUnknown(UnknownReason.ReadFailed, r));
    }

    [Fact]
    public void OtherGpu_HasNoReaderAndDoesNotAffectMachine()
    {
        var readings = GpuEvaluator.Evaluate([], 1, Now, "0.1.0", Config, _history);

        AssertUnknown(UnknownReason.NoReader, Assert.Single(readings));
        Assert.False(Summary(readings).AffectsParent);
    }

    [Theory]
    [InlineData(89, HealthStatus.Ok)]
    [InlineData(90, HealthStatus.Warning)]
    [InlineData(100, HealthStatus.Critical)]
    public void Temperature_UsesManufacturerLimits(int degrees, HealthStatus expected)
    {
        var reading = Evaluate(WithEcc with { TemperatureC = (decimal)degrees })["gpu.temperature"];

        Assert.Equal(expected, reading.Indicator!.Status);
        Assert.Equal(new Threshold(ThresholdOperator.AtLeast, 90, 100), reading.ManufacturerThreshold);
    }

    [Fact]
    public void Temperature_WithoutValidLimits_IsNeverOk()
    {
        Reading Temperature(GpuInput gpu) => Evaluate(gpu)["gpu.temperature"];

        var informational = Temperature(
            WithEcc with { SlowdownC = SourceValue.NotSupported, ShutdownC = SourceValue.NotSupported });
        Assert.Equal(60, informational.Value);
        Assert.Null(informational.Indicator);

        AssertUnknown(
            UnknownReason.ReadFailed,
            Temperature(WithEcc with { SlowdownC = SourceValue.Failed, ShutdownC = SourceValue.Failed }));
        AssertUnknown(UnknownReason.ReadFailed, Temperature(WithEcc with { SlowdownC = 0m }));
        AssertUnknown(UnknownReason.ReadFailed, Temperature(WithEcc with { SlowdownC = 110m }));
        AssertUnknown(UnknownReason.ReadFailed, Temperature(WithEcc with { TemperatureC = 151m }));
    }

    [Fact]
    public void AnyDoubleBitError_IsCritical() =>
        Assert.Equal(
            HealthStatus.Critical, Evaluate(WithEcc with { UncorrectedEcc = 1m })["gpu.ecc.dbe"].Indicator!.Status);

    [Fact]
    public void AccumulatedCounters_WarnWhenTheyGrow()
    {
        var gpu = WithEcc with { RemappedRows = 0m };
        Evaluate(gpu);
        var readings = Evaluate(gpu with { CorrectedEcc = 1m, RetiredPages = 1m, RemappedRows = 1m }, 1);

        Assert.Equal(HealthStatus.Warning, readings["gpu.ecc.sbe.growth"].Indicator!.Status);
        Assert.Equal(HealthStatus.Warning, readings["gpu.retired_pages.growth"].Indicator!.Status);
        Assert.Equal(HealthStatus.Warning, readings["gpu.remapped_rows.growth"].Indicator!.Status);
    }

    [Fact]
    public void RowRemapping_PendingIsWarningAndFailureIsCritical()
    {
        var healthy = WithEcc with { RemapPending = 0m, RemapFailed = 0m };
        Assert.Equal(HealthStatus.Ok, Evaluate(healthy)["gpu.remap_pending"].Indicator!.Status);
        Assert.Equal(HealthStatus.Ok, Evaluate(healthy)["gpu.remap_failed"].Indicator!.Status);

        var pending = Evaluate(healthy with { RemapPending = 1m })["gpu.remap_pending"];
        Assert.Equal(HealthStatus.Warning, pending.Indicator!.Status);
        Assert.Contains("reiniciar la GPU", pending.Explanation);

        var failed = Evaluate(healthy with { RemapFailed = 1m })["gpu.remap_failed"];
        Assert.Equal(HealthStatus.Critical, failed.Indicator!.Status);
        Assert.Contains("diagnóstico de NVIDIA", failed.Explanation);

        // Antes se podía leer, así que ya no puede ser «no soportado».
        AssertUnknown(UnknownReason.ReadFailed, Evaluate(WithEcc, 1)["gpu.remap_failed"]);
    }

    [Fact]
    public void CounterThatStopsBeingSupported_IsReadFailure()
    {
        Evaluate(WithEcc);

        var readings = Evaluate(WithoutEcc, 1);

        AssertUnknown(UnknownReason.ReadFailed, readings["gpu.ecc.sbe.growth"]);
        AssertUnknown(UnknownReason.ReadFailed, readings["gpu.ecc.dbe"]);
    }

    [Theory]
    [InlineData(0, true, false)]   // NVML_SUCCESS
    [InlineData(3, false, true)]   // NVML_ERROR_NOT_SUPPORTED
    [InlineData(13, false, true)]  // NVML_ERROR_FUNCTION_NOT_FOUND
    [InlineData(15, false, false)] // NVML_ERROR_GPU_IS_LOST
    [InlineData(999, false, false)]
    public void NvmlCodes_DistinguishUnsupportedFromFailure(int code, bool known, bool unsupported)
    {
        var value = Nvml.ToValue(code, 5);

        Assert.Equal(known ? 5 : null, value.Value);
        Assert.Equal(unsupported, value.IsNotSupported);
    }

    [Fact]
    public void RenamedFunction_FallsBackToOldName()
    {
        var calls = new List<string>();
        int New(out ulong value) { calls.Add("nueva"); value = 0; throw new EntryPointNotFoundException(); }
        int Old(out ulong value) { calls.Add("antigua"); value = 4; return 0; }
        int Missing(out ulong value) { value = 0; throw new EntryPointNotFoundException(); }

        Assert.Equal(4, Nvml.Call<ulong>(v => v, New, Old).Value);
        Assert.Equal(["nueva", "antigua"], calls);
        Assert.True(Nvml.Call<ulong>(v => v, Missing, Missing).IsNotSupported);
    }
}
