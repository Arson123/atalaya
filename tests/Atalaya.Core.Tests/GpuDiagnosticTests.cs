using System.Text.Json.Nodes;
using Atalaya.Core;
using Atalaya.Core.Active;
using Atalaya.Linux;

namespace Atalaya.Tests;

/// <summary>Diagnóstico de GPU con DCGM (HU-040). dcgmi y NVML son simulados: nada toca el hardware.</summary>
public sealed class GpuDiagnosticTests
{
    private const string Dcgmi = "/usr/bin/dcgmi";

    private sealed class FakePrograms
    {
        public List<string> Calls { get; } = [];

        public List<TimeSpan> Timeouts { get; } = [];

        public ProcessResult? Diag { get; set; } = new(0, Output(("Deployment", "Pass"), ("Memory", "Pass")));

        public Task<ProcessResult?> Run(string path, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add(string.Join(' ', [path, .. arguments]));
            Timeouts.Add(timeout);
            return Task.FromResult(path == Dcgmi ? Diag : new ProcessResult(0, ""));
        }
    }

    /// <summary>Salida de dcgmi diag -j con la estructura de dcgmi/Diag.cpp (DCGM 4).</summary>
    private static string Output(params (string Name, string Status)[] tests)
    {
        var list = new JsonArray();
        foreach (var (name, status) in tests)
        {
            list.Add(new JsonObject
            {
                ["name"] = name,
                ["results"] = new JsonArray(new JsonObject
                {
                    ["entity_group"] = "GPU",
                    ["entity_id"] = 0,
                    ["status"] = status,
                    ["warnings"] = new JsonArray(new JsonObject { ["warning"] = "detalle con la serie 1234567890" }),
                }),
                ["test_summary"] = new JsonObject { ["status"] = status },
            });
        }

        return new JsonObject
        {
            ["DCGM Diagnostic"] = new JsonObject
            {
                ["test_categories"] = new JsonArray(new JsonObject { ["category"] = "Deployment", ["tests"] = list }),
            },
        }.ToJsonString();
    }

    private static ActiveTestDefinition Level(int level, FakePrograms programs, bool? idle = true) =>
        new GpuDiagnostic(Dcgmi, _ => idle, programs.Run).Definitions.Single(d => d.Id == $"gpu.dcgm.{level}");

    [Fact]
    public void Catalog_HasThreeManualLevels_ThatNeverModifyData()
    {
        var definitions = new GpuDiagnostic(Dcgmi, _ => true).Definitions;

        Assert.Equal(["gpu.dcgm.1", "gpu.dcgm.2", "gpu.dcgm.3"], definitions.Select(d => d.Id));
        Assert.All(definitions, d => Assert.True(d.ManualOnly));
        Assert.All(definitions, d => Assert.False(d.ModifiesData));
        Assert.Equal([TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(15)], definitions.Select(d => d.EstimatedDuration));
    }

    [Theory]
    [InlineData(1, null, "/usr/bin/dcgmi diag -r 1 -j")]
    [InlineData(2, "0", "/usr/bin/dcgmi diag -r 2 -j -i 0")]
    [InlineData(3, "3", "/usr/bin/dcgmi diag -r 3 -j -i 3")]
    public async Task Run_UsesFixedArguments(int level, string? target, string call)
    {
        var programs = new FakePrograms();

        var result = await Level(level, programs).Run(target, CancellationToken.None);

        Assert.True(result.Passed);
        Assert.Equal([call], programs.Calls);
    }

    [Theory]
    [InlineData("0;rm")]
    [InlineData("-1")]
    [InlineData("gpu:0")]
    [InlineData("1000")]
    [InlineData("")]
    public async Task Run_RejectsAnythingButAGpuNumber(string target)
    {
        var programs = new FakePrograms();

        await Assert.ThrowsAsync<ArgumentException>(() => Level(1, programs).Run(target, CancellationToken.None));
        Assert.Empty(programs.Calls);
    }

    [Theory]
    [InlineData(2, false, "tiene trabajos")]
    [InlineData(3, false, "tiene trabajos")]
    [InlineData(2, null, "no se pudo comprobar")]
    [InlineData(3, null, "no se pudo comprobar")]
    public async Task HeavyLevels_AreRejected_UnlessTheGpuIsConfirmedIdle(int level, bool? idle, string reason)
    {
        var programs = new FakePrograms();

        var e = await Assert.ThrowsAsync<ActiveTestRejectedException>(() => Level(level, programs, idle).Run("0", CancellationToken.None));

        Assert.Contains(reason, e.Message);
        Assert.Empty(programs.Calls);
    }

    [Fact]
    public async Task HeavyLevels_CheckTheTargetGpu()
    {
        int? checkedGpu = -1;
        var programs = new FakePrograms();
        var level = new GpuDiagnostic(Dcgmi, gpu => { checkedGpu = gpu; return true; }, programs.Run).Definitions[1];

        await level.Run("2", CancellationToken.None);

        Assert.Equal(2, checkedGpu);
    }

    [Fact]
    public async Task LevelOne_DoesNotNeedAnIdleGpu()
    {
        var programs = new FakePrograms();

        var result = await Level(1, programs, idle: false).Run(null, CancellationToken.None);

        Assert.True(result.Passed);
    }

    [Fact]
    public async Task AnyFail_FailsTheTest_AndNamesWarningsAndSkips()
    {
        var programs = new FakePrograms
        {
            Diag = new(226, Output(("Deployment", "Pass"), ("Memory", "Fail"), ("PCIe", "Warn"), ("Targeted Power", "Skip"))),
        };

        var result = await Level(1, programs).Run(null, CancellationToken.None);

        Assert.False(result.Passed);
        Assert.Contains("fallos en: Memory", result.Detail);
        Assert.Contains("avisos en: PCIe", result.Detail);
        Assert.Contains("omitidas: Targeted Power", result.Detail);
        Assert.DoesNotContain("1234567890", result.Detail);
    }

    [Fact]
    public async Task Warnings_DoNotFail_ButAreReported()
    {
        var programs = new FakePrograms { Diag = new(0, Output(("Deployment", "Pass"), ("PCIe", "Warn"))) };

        var result = await Level(1, programs).Run(null, CancellationToken.None);

        Assert.True(result.Passed);
        Assert.Contains("avisos en: PCIe", result.Detail);
    }

    [Fact]
    public async Task ResultsWithoutSummary_UseTheWorstEntity()
    {
        var json = JsonNode.Parse(Output(("Memory", "Pass")))!;
        var test = json["DCGM Diagnostic"]!["test_categories"]![0]!["tests"]![0]!.AsObject();
        test.Remove("test_summary");
        test["results"]!.AsArray().Add(new JsonObject { ["entity_id"] = 1, ["status"] = "Fail" });
        var programs = new FakePrograms { Diag = new(0, json.ToJsonString()) };

        var result = await Level(1, programs).Run(null, CancellationToken.None);

        Assert.False(result.Passed);
    }

    [Theory]
    [InlineData("""{ "DCGM Diagnostic": { "version": "4.2.3", "runtime_error": "Error: unable to establish a connection to the host engine" } }""", "unable to establish")]
    [InlineData("no es JSON", "resultado válido")]
    [InlineData("""{ "DCGM Diagnostic": { "test_categories": [] } }""", "ninguna prueba")]
    [InlineData("""{ "otro": 1 }""", "resultado válido")]
    public async Task UnusableOutput_IsAnError_NeverPassed(string output, string reason)
    {
        var programs = new FakePrograms { Diag = new(1, output) };

        var e = await Assert.ThrowsAsync<IOException>(() => Level(1, programs).Run(null, CancellationToken.None));

        Assert.Contains(reason, e.Message);
    }

    [Fact]
    public async Task OnlySkippedTests_IsAnError()
    {
        var programs = new FakePrograms { Diag = new(0, Output(("Memory", "Skip"))) };

        await Assert.ThrowsAsync<IOException>(() => Level(1, programs).Run(null, CancellationToken.None));
    }

    [Fact]
    public async Task MissingDcgmiOrTimeout_IsAnError_AndStopsTheDiagnostic()
    {
        var programs = new FakePrograms { Diag = null };

        var e = await Assert.ThrowsAsync<IOException>(() => Level(3, programs).Run(null, CancellationToken.None));

        Assert.Contains("DCGM", e.Message);
        Assert.Equal("/usr/bin/env DCGMI_STOP_DIAG_HOSTNAME=localhost /usr/bin/dcgmi diag", programs.Calls[^1]);
    }

    [Fact]
    public async Task Cancel_StopsTheDiagnosticInTheHostEngine()
    {
        var programs = new FakePrograms();

        await Level(2, programs).Cancel("0", CancellationToken.None);

        Assert.Equal(["/usr/bin/env DCGMI_STOP_DIAG_HOSTNAME=localhost /usr/bin/dcgmi diag"], programs.Calls);
    }

    [Fact]
    public async Task Timeouts_GrowWithTheLevel()
    {
        var programs = new FakePrograms();

        foreach (var level in new[] { 1, 2, 3 })
            await Level(level, programs).Run(null, CancellationToken.None);

        Assert.True(programs.Timeouts[0] < programs.Timeouts[1] && programs.Timeouts[1] < programs.Timeouts[2]);
        Assert.True(programs.Timeouts[2] > TimeSpan.FromMinutes(15));
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(7, 0, false)]
    [InlineData(0, 7, false)]
    [InlineData(7, 3, false)]
    [InlineData(0, 3, null)]
    [InlineData(4, 0, null)]
    public void Nvml_Idle_OnlyWhenBothQueriesConfirmNoProcesses(int compute, int graphics, bool? idle) =>
        Assert.Equal(idle, Nvml.Idle(compute, graphics));
}
