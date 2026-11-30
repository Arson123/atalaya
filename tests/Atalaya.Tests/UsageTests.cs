using System.Diagnostics;
using Atalaya.Core;
using Atalaya.Windows;

namespace Atalaya.Tests;

public sealed class UsageTests : IDisposable
{
    private const decimal Megabyte = 1024 * 1024;
    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");
    private HistoryStore _history;

    public UsageTests()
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

    private static UsageSample Sample(
        decimal hours = 1, decimal cpuSeconds = 10, decimal megabytes = 50, int day = 0, string version = "1.0") =>
        new(version, Now.AddDays(day), hours * 3600, cpuSeconds, megabytes * Megabyte, Processors: 10);

    private void Save(string service, UsageSample sample) => _history.SaveUsage(service, sample);

    private UsageSummary? Summary(string version = "1.0") => UsageSummary.Create(_history.ReadUsage(version));

    [Fact]
    public void SameRun_IsUpdatedInsteadOfAddedTwice_EvenAfterRestart()
    {
        Save(UsageServices.Collector, Sample(hours: 1));
        Save(UsageServices.Collector, Sample(hours: 2));
        _history.Dispose();
        _history = Open();
        Save(UsageServices.Collector, Sample(hours: 3));

        Assert.Equal(Sample(hours: 3), Assert.Single(_history.ReadUsage("1.0")).Sample);
    }

    [Fact]
    public void Summary_AddsRunsAndUsesTheMostCautiousValues()
    {
        // 10 procesadores: en 10 horas hay 360.000 segundos de CPU disponibles.
        Save(UsageServices.Collector, Sample(hours: 4, cpuSeconds: 1000, megabytes: 90, day: 0));
        Save(UsageServices.Collector, Sample(hours: 6, cpuSeconds: 800, megabytes: 70, day: 1));
        Save(UsageServices.SmartReader, Sample(hours: 9, cpuSeconds: 324, megabytes: 30));

        var summary = Summary()!;

        var collector = summary.Services.Single(s => s.Service == UsageServices.Collector);
        Assert.Equal(new ServiceUsage(UsageServices.Collector, 10m, 0.5m, 90m), collector);
        // Horas del servicio que tiene menos; CPU y memoria, sumadas.
        Assert.Equal(9m, summary.Hours);
        Assert.Equal(0.6m, summary.CpuPercent);
        Assert.Equal(120m, summary.PeakMegabytes);
        Assert.False(summary.IsAccepted);
    }

    [Fact]
    public void Versions_AreNeverMixed()
    {
        foreach (var service in new[] { UsageServices.Collector, UsageServices.SmartReader })
        {
            Save(service, Sample(hours: 100, day: 0, version: "1.0"));
            Save(service, Sample(hours: 5, day: 1, version: "2.0"));
        }

        Assert.Equal(100m, Summary("1.0")!.Hours);
        Assert.Equal(5m, Summary("2.0")!.Hours);
        Assert.Null(Summary("3.0"));
    }

    [Theory]
    [InlineData(UsageServices.Collector)]
    [InlineData(UsageServices.SmartReader)]
    public void MissingService_IsNotAvailableInsteadOfZero(string onlyService)
    {
        Assert.Null(Summary());

        Save(onlyService, Sample(hours: 500));

        Assert.Null(Summary());
    }

    [Theory]
    [InlineData(168, 0.99, 200, true)]
    [InlineData(167.99, 0.99, 200, false)]
    [InlineData(168, 1, 200, false)]
    [InlineData(168, 0.99, 200.01, false)]
    public void Acceptance_UsesExactLimits(double hours, double cpuPercent, double megabytes, bool accepted)
    {
        var activeSeconds = (decimal)hours * 3600;
        // Cada servicio aporta la mitad de la CPU y de la memoria.
        var cpu = activeSeconds * 10 * (decimal)cpuPercent / 100 / 2;
        foreach (var service in new[] { UsageServices.Collector, UsageServices.SmartReader })
            Save(service, Sample((decimal)hours, cpu, (decimal)megabytes / 2));

        Assert.Equal(accepted, Summary()!.IsAccepted);
    }

    public static TheoryData<UsageSample> InvalidSamples => new()
    {
        Sample() with { Version = " " },
        Sample() with { ActiveSeconds = 0 },
        Sample() with { ActiveSeconds = -1 },
        Sample() with { CpuSeconds = -1 },
        Sample() with { PeakPrivateBytes = 0 },
        Sample() with { Processors = 0 },
    };

    [Theory]
    [MemberData(nameof(InvalidSamples))]
    public void InvalidSample_IsNotStored(UsageSample sample)
    {
        Save(UsageServices.Collector, sample);

        Assert.Empty(_history.ReadUsage(sample.Version));
    }

    [Fact]
    public void Rotation_KeepsUsage()
    {
        Save(UsageServices.Collector, Sample(day: -400));

        _history.DeleteBefore(Now);

        Assert.Single(_history.ReadUsage("1.0"));
    }

    [Fact]
    public void SmartReport_CarriesUsage_AndWorksWithoutIt()
    {
        var path = Path.Combine(_directory, "smart.json");

        SmartReport.Write(path, new(Now, [], Sample()));
        Assert.Equal(Sample(), SmartReport.Read(path, Now, TimeSpan.FromHours(1))!.Usage);

        SmartReport.Write(path, new(Now, []));
        Assert.Null(SmartReport.Read(path, Now, TimeSpan.FromHours(1))!.Usage);

        // Informe de una versión anterior, sin este campo.
        File.WriteAllText(path, """{ "time": "2026-06-30T12:00:00+00:00", "results": [] }""");
        Assert.NotNull(SmartReport.Read(path, Now, TimeSpan.FromHours(1)));
    }

    [Fact]
    public async Task ResourceUsage_IncludesProcessesThatAlreadyExited()
    {
        using var usage = ResourceUsage.TryStart();
        Assert.NotNull(usage);
        var before = usage.Read("1.0")!;

        // Consume CPU y termina antes de la segunda lectura.
        using var child = Process.Start(new ProcessStartInfo(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
            ["/d", "/c", "for /L %i in (1,1,300000) do @rem"]) { CreateNoWindow = true })!;
        await child.WaitForExitAsync();
        var childSeconds = (decimal)child.TotalProcessorTime.TotalSeconds;
        var after = usage.Read("1.0")!;

        Assert.True(childSeconds > 0.05m, $"El proceso hijo solo usó {childSeconds} s");
        Assert.True(after.CpuSeconds - before.CpuSeconds >= childSeconds * 0.95m);
        Assert.True(after.ActiveSeconds > before.ActiveSeconds);
        Assert.Equal(before.RunStart, after.RunStart);
        Assert.Equal(Environment.ProcessorCount, after.Processors);
        Assert.Equal("1.0", after.Version);
    }

    [Fact]
    public void ResourceUsage_RecordsPeakPrivateMemory()
    {
        using var usage = ResourceUsage.TryStart();
        var block = GC.AllocateUninitializedArray<byte>(100 * 1024 * 1024);
        for (var i = 0; i < block.Length; i += 4096)
            block[i] = 1;
        GC.KeepAlive(block);

        Assert.True(usage!.Read("1.0")!.PeakPrivateBytes >= 100 * Megabyte);
    }
}
