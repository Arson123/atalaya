using System.Text.Json.Nodes;
using Atalaya.Core;
using Atalaya.Core.Active;

namespace Atalaya.Tests;

/// <summary>Autotests SMART (HU-039). smartctl es simulado: nada toca el hardware.</summary>
public sealed class SmartSelfTestTests
{
    private const string Scan = """{ "devices": [ { "name": "/dev/sda", "type": "sat" }, { "name": "/dev/nvme0", "type": "nvme" } ] }""";

    /// <summary>smartctl simulado: registra cada llamada y responde según el disco y la orden.</summary>
    private sealed class FakeSmartctl
    {
        public List<string> Calls { get; } = [];

        public string ScanJson { get; set; } = Scan;

        public int StartExitCode { get; set; }

        /// <summary>Respuestas sucesivas de estado por disco; la última se repite.</summary>
        public Dictionary<string, Queue<string>> Status { get; } = [];

        public int Waits { get; private set; }

        public Task<ProcessResult?> Call(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add(string.Join(' ', arguments));
            var device = arguments[^1];
            ProcessResult? result = arguments switch
            {
                ["--scan", "-j"] => new(0, ScanJson),
                [.., "-t", _, "-d", _, _] => new(StartExitCode, "{}"),
                [.., "-X", "-d", _, _] => new(0, "{}"),
                [.., "-c", "-l", "selftest", "-d", _, _] when Status.TryGetValue(device, out var queue) =>
                    new(0, queue.Count > 1 ? queue.Dequeue() : queue.Peek()),
                _ => null,
            };
            return Task.FromResult(result);
        }

        public Task Wait(TimeSpan interval, CancellationToken cancellationToken)
        {
            Assert.Equal(SmartSelfTest.PollInterval, interval);
            Waits++;
            return Task.CompletedTask;
        }
    }

    private static string Ata(int status, bool? passed = null, bool supported = true, int shortMinutes = 2, int extendedMinutes = 90)
    {
        var json = new JsonObject
        {
            ["model_name"] = "Disco A",
            ["serial_number"] = "SERIE-SECRETA",
            ["ata_smart_data"] = new JsonObject
            {
                ["capabilities"] = new JsonObject { ["self_tests_supported"] = supported },
                ["self_test"] = new JsonObject
                {
                    ["status"] = new JsonObject { ["value"] = status, ["string"] = Text(status) },
                    ["polling_minutes"] = new JsonObject { ["short"] = shortMinutes, ["extended"] = extendedMinutes },
                },
            },
        };
        if (passed is { } p)
            json["ata_smart_data"]!["self_test"]!["status"]!["passed"] = p;
        return json.ToJsonString();

        static string Text(int status) => (status >> 4) switch
        {
            0 => "completed without error",
            1 => "was aborted by the host",
            7 => "completed with error (read test element)",
            15 => $"in progress, {status & 0xf}0% remaining",
            _ => "otro",
        };
    }

    private static string Nvme(int operation, int? code = null, int? result = null)
    {
        var log = new JsonObject
        {
            ["current_self_test_operation"] = new JsonObject { ["value"] = operation },
        };
        if (code is { } c)
        {
            log["table"] = new JsonArray(new JsonObject
            {
                ["self_test_code"] = new JsonObject { ["value"] = c },
                ["self_test_result"] = new JsonObject { ["value"] = result, ["string"] = result == 7 ? "Completed: failed segments" : "Completed without error" },
            });
        }

        return new JsonObject { ["model_name"] = "Disco B", ["serial_number"] = "OTRA-SERIE", ["nvme_self_test_log"] = log }.ToJsonString();
    }

    private static FakeSmartctl Disks(string[] sda, string[] nvme)
    {
        var fake = new FakeSmartctl();
        fake.Status["/dev/sda"] = new(sda);
        fake.Status["/dev/nvme0"] = new(nvme);
        return fake;
    }

    private static ActiveTestDefinition Definition(FakeSmartctl fake, string id, bool detectSata = false) =>
        new SmartSelfTest(fake.Call, detectSata, fake.Wait).Definitions.Single(d => d.Id == id);

    [Fact]
    public void Catalog_HasShortAndLong_AndNeitherModifiesData()
    {
        var catalog = ActiveTestCatalog.Create("/usr/sbin/smartctl");

        Assert.Equal(["smart.short", "smart.long"], catalog.Select(t => t.Id));
        Assert.All(catalog, t => Assert.False(t.ModifiesData, t.Id));
    }

    [Fact]
    public void TheReader_NeverStartsOrStopsATest()
    {
        foreach (var detectSata in new[] { false, true })
        {
            var arguments = SmartctlRunner.ReadArguments(new("/dev/sda", "scsi"), detectSata);
            Assert.DoesNotContain("-t", arguments);
            Assert.DoesNotContain("-X", arguments);
        }
    }

    [Fact]
    public async Task Short_UsesFixedArguments_AndPassesWhenEveryDiskPasses()
    {
        var fake = Disks([Ata(0x00), Ata(0xF5), Ata(0x00, passed: true)], [Nvme(0), Nvme(1), Nvme(0, code: 1, result: 0)]);

        var result = await Definition(fake, "smart.short").Run(null, CancellationToken.None);

        Assert.True(result.Passed);
        Assert.Equal(
            [
                "--scan -j",
                "-j -i -c -l selftest -d sat /dev/sda",
                "-j -t short -d sat /dev/sda",
                "-j -i -c -l selftest -d nvme /dev/nvme0",
                "-j -t short -d nvme /dev/nvme0",
                "-j -i -c -l selftest -d sat /dev/sda",
                "-j -i -c -l selftest -d nvme /dev/nvme0",
                "-j -i -c -l selftest -d sat /dev/sda",
                "-j -i -c -l selftest -d nvme /dev/nvme0",
            ],
            fake.Calls);
        Assert.Equal(2, fake.Waits);
        Assert.Contains("/dev/sda (Disco A): correcto", result.Detail);
        Assert.Contains("/dev/nvme0 (Disco B): correcto", result.Detail);
        Assert.DoesNotContain("SERIE", result.Detail);
    }

    [Fact]
    public async Task Long_UsesLong_AndTheLinuxSataDetection()
    {
        var fake = new FakeSmartctl { ScanJson = """{ "devices": [ { "name": "/dev/sda", "type": "scsi" } ] }""" };
        fake.Status["/dev/sda"] = new([Ata(0x00), Ata(0x00, passed: true)]);

        var result = await Definition(fake, "smart.long", detectSata: true).Run(null, CancellationToken.None);

        Assert.True(result.Passed);
        Assert.Contains("-j -t long -d sat,auto /dev/sda", fake.Calls);
    }

    [Fact]
    public async Task OnlyDisksInTheScanList_CanBeTargets()
    {
        var fake = Disks([Ata(0x00), Ata(0x00, passed: true)], [Nvme(0)]);

        var error = await Assert.ThrowsAsync<ArgumentException>(
            () => Definition(fake, "smart.short").Run("/dev/sdz; reboot", CancellationToken.None));

        Assert.Contains("no está en la lista", error.Message);
        Assert.Equal(["--scan -j"], fake.Calls);

        var target = await Definition(fake, "smart.short").Run("/dev/sda", CancellationToken.None);
        Assert.True(target.Passed);
        Assert.DoesNotContain(fake.Calls, c => c.Contains("nvme0", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AFailedDisk_FailsTheTest_AndIsExplained()
    {
        var ata = Disks([Ata(0x00), Ata(0x72, passed: false)], [Nvme(0), Nvme(0, code: 1, result: 0)]);
        var ataResult = await Definition(ata, "smart.short").Run(null, CancellationToken.None);
        Assert.False(ataResult.Passed);
        Assert.Contains("/dev/sda (Disco A): con errores (completed with error (read test element))", ataResult.Detail);

        var nvme = Disks([Ata(0x00), Ata(0x00, passed: true)], [Nvme(0), Nvme(0, code: 2, result: 7)]);
        var nvmeResult = await Definition(nvme, "smart.long").Run(null, CancellationToken.None);
        Assert.False(nvmeResult.Passed);
        Assert.Contains("/dev/nvme0 (Disco B): con errores (Completed: failed segments)", nvmeResult.Detail);
    }

    [Fact]
    public async Task DisksWithoutSelfTests_AreNotFailures_UnlessNoDiskHasThem()
    {
        var one = Disks([Ata(0x00, supported: false)], [Nvme(0), Nvme(0, code: 1, result: 0)]);
        var result = await Definition(one, "smart.short").Run(null, CancellationToken.None);
        Assert.True(result.Passed);
        Assert.Contains("/dev/sda (Disco A): no admite autotests", result.Detail);
        Assert.DoesNotContain("-j -t short -d sat /dev/sda", one.Calls);

        var none = new FakeSmartctl();
        none.Status["/dev/sda"] = new([Ata(0x00, supported: false)]);
        none.Status["/dev/nvme0"] = new(["""{ "model_name": "Disco B" }"""]);
        var error = await Assert.ThrowsAsync<IOException>(() => Definition(none, "smart.short").Run(null, CancellationToken.None));
        Assert.Contains("ningún disco admite autotests", error.Message);
    }

    [Fact]
    public async Task ATestAlreadyRunning_OrAStartThatFails_IsAnError()
    {
        var running = Disks([Ata(0xF3)], [Nvme(0), Nvme(0, code: 1, result: 0)]);
        var error = await Assert.ThrowsAsync<IOException>(() => Definition(running, "smart.short").Run(null, CancellationToken.None));
        Assert.Contains("/dev/sda (Disco A): error: ya tenía un autotest en curso", error.Message);
        Assert.DoesNotContain("-j -t short -d sat /dev/sda", running.Calls);

        var notStarted = Disks([Ata(0x00)], [Nvme(0)]);
        notStarted.StartExitCode = 4;
        var failed = await Assert.ThrowsAsync<IOException>(() => Definition(notStarted, "smart.short").Run(null, CancellationToken.None));
        Assert.Contains("no se pudo iniciar", failed.Message);
    }

    [Fact]
    public async Task ATestThatTakesTooLong_IsStopped()
    {
        // 2 × 1 minuto + 5 minutos = 7 minutos = 14 consultas de 30 s.
        var fake = new FakeSmartctl { ScanJson = """{ "devices": [ { "name": "/dev/sda", "type": "sat" } ] }""" };
        fake.Status["/dev/sda"] = new([Ata(0x00, shortMinutes: 1), Ata(0xF9, shortMinutes: 1)]);

        var error = await Assert.ThrowsAsync<IOException>(() => Definition(fake, "smart.short").Run(null, CancellationToken.None));

        Assert.Equal(14, fake.Waits);
        Assert.Equal("-j -X -d sat /dev/sda", fake.Calls[^1]);
        Assert.Contains("superó el tiempo previsto", error.Message);
    }

    [Fact]
    public async Task Cancel_StopsTheTest_WithoutWakingDisksInStandby()
    {
        var fake = new FakeSmartctl();

        var test = Definition(fake, "smart.short");
        await test.Cancel(null, CancellationToken.None);
        await test.Cancel("/dev/nvme0", CancellationToken.None);
        await test.Cancel("/dev/otro", CancellationToken.None);

        Assert.Equal(
            [
                "--scan -j",
                "-j -n standby,3 -X -d sat /dev/sda",
                "-j -n standby,3 -X -d nvme /dev/nvme0",
                "--scan -j",
                "-j -n standby,3 -X -d nvme /dev/nvme0",
                "--scan -j",
            ],
            fake.Calls);
    }

    [Fact]
    public async Task Estimate_IsTheSlowestDisk()
    {
        var fake = Disks([Ata(0x00, shortMinutes: 3, extendedMinutes: 90)], [Nvme(0)]);

        Assert.Equal(TimeSpan.FromMinutes(3), await Definition(fake, "smart.short").Estimate!(null, CancellationToken.None));
        // smartctl no da la duración del autotest extendido de NVMe: se usa una estimación prudente.
        Assert.Equal(TimeSpan.FromMinutes(120), await Definition(fake, "smart.long").Estimate!(null, CancellationToken.None));
        Assert.Equal(TimeSpan.FromMinutes(90), await Definition(fake, "smart.long").Estimate!("/dev/sda", CancellationToken.None));
        Assert.Null(await Definition(new FakeSmartctl { ScanJson = "no" }, "smart.long").Estimate!(null, CancellationToken.None));
    }
}
