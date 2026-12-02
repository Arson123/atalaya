using System.Net.Sockets;
using Atalaya.Core;
using Atalaya.Linux;
using Atalaya.Service.Linux;

namespace Atalaya.Tests;

public sealed class LinuxServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(3);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");

    public LinuxServiceTests() => Directory.CreateDirectory(_directory);

    private string File(string name) => Path.Combine(_directory, name);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static readonly ReaderReport Report = new(
        Now, new([new("BANK 0/DIMM_A1", 16)], false), new("invocacion", true, [new(Now, MachineCheckKind.Corrected)]));

    [Fact]
    public void ReaderReport_RoundTrip_AndRejectsOldFutureOrDamagedReports()
    {
        ReaderReportFile.Write(File("reader.json"), Report);
        var read = ReaderReportFile.Read(File("reader.json"), Now.AddMinutes(1), MaxAge)!;
        Assert.Equal(Report.Smbios!.Modules, read.Smbios!.Modules);
        Assert.Equal(Report.Rasdaemon!.Events, read.Rasdaemon!.Events);
        Assert.Equal([File("reader.json")], Directory.GetFiles(_directory));

        Assert.Null(ReaderReportFile.Read(File("reader.json"), Now.AddMinutes(3.1), MaxAge));
        Assert.Null(ReaderReportFile.Read(File("reader.json"), Now.AddMinutes(-1.1), MaxAge));
        System.IO.File.WriteAllText(File("reader.json"), "{dañado");
        Assert.Null(ReaderReportFile.Read(File("reader.json"), Now, MaxAge));
        Assert.Null(ReaderReportFile.Read(File("no-existe.json"), Now, MaxAge));
    }

    [Fact]
    public void ReaderReport_GivesEachPluginItsPart_OrNothingIfMissing()
    {
        Assert.Equal(PluginOutput.ToJson(Report.Smbios), ReaderReportFile.PluginJson(PluginNames.Smbios, Report));
        Assert.Equal(PluginOutput.ToJson(Report.Rasdaemon), ReaderReportFile.PluginJson(PluginNames.Rasdaemon, Report));
        // Un dato que el lector no pudo leer es un fallo, no una lista vacía.
        Assert.Equal(
            PluginOutput.ToJson<SmbiosMemoryInput?>(null),
            ReaderReportFile.PluginJson(PluginNames.Smbios, Report with { Smbios = null }));
        Assert.Null(ReaderReportFile.PluginJson(PluginNames.Smbios, null));
        Assert.Null(ReaderReportFile.PluginJson(PluginNames.Sensors, Report));
    }

    [Fact]
    public void FindUid_ReadsThePasswordFile()
    {
        System.IO.File.WriteAllText(
            File("passwd"), "root:x:0:0:root:/root:/bin/bash\natalaya:x:998:998::/nonexistent:/usr/sbin/nologin\nmal:x:abc:1::/:/bin/sh\n");

        Assert.Equal(998u, SnapshotSocket.FindUid("atalaya", File("passwd")));
        Assert.Null(SnapshotSocket.FindUid("mal", File("passwd")));
        Assert.Null(SnapshotSocket.FindUid("otro", File("passwd")));
        Assert.Null(SnapshotSocket.FindUid("atalaya", File("no-existe")));
    }

    [Theory]
    [InlineData(true, "0 755 directory", "0 755 directory", "0 755 directory", "0 755 regular file")]
    [InlineData(false, "0 755 directory", "0 757 directory", "0 755 directory", "0 755 regular file")]
    [InlineData(false, "0 755 directory", "0 755 directory", "0 755 directory", "0 775 regular file")]
    [InlineData(false, "0 755 directory", "0 755 directory", "1000 755 directory", "0 755 regular file")]
    [InlineData(false, "0 755 directory", "0 777 symbolic link", "0 755 directory", "0 755 regular file")]
    [InlineData(false, "0 755 directory", "0 755 directory", "0 755 directory")]
    [InlineData(false, "0 755 directory", "0 755 directory", "0 755 directory", "0 755 directory")]
    [InlineData(false, "0 755 directory", "0 755 directory", "0 755 directory", "x 755 regular file")]
    public void Smartctl_MustBeProtectedAlongItsWholePath(bool expected, params string[] lines) =>
        Assert.Equal(expected, Protection.IsProtected(lines, expectedLines: 4));

    [Theory]
    [InlineData("passed", "2026-06-29", MemoryTestOutcome.Passed)]
    [InlineData("failed", "2026-06-30", MemoryTestOutcome.Failed)]
    public void MemoryTest_AcceptsTodayOrEarlier(string result, string date, MemoryTestOutcome expected)
    {
        var parsed = AdminCommands.ParseMemoryTest(result, date, TimeZoneInfo.Utc)!.Value;

        Assert.Equal(expected, parsed.Outcome);
        Assert.Equal(DateTimeOffset.Parse($"{date}T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture), parsed.Time);
    }

    [Theory]
    [InlineData("passed", "30/06/2026")]
    [InlineData("ok", "2026-06-29")]
    [InlineData("inconclusive", "2026-06-29")]
    [InlineData("passed", "2026-02-30")]
    [InlineData("passed", "")]
    public void MemoryTest_RejectsInvalidInput(string result, string date) =>
        Assert.Null(AdminCommands.ParseMemoryTest(result, date, TimeZoneInfo.Utc));

    [LinuxFact]
    public async Task Socket_SendsTheSnapshot_OnlyFromTheExpectedAccount_AndNeverReads()
    {
        // El atributo CA1416 no reconoce LinuxFact.
        if (!OperatingSystem.IsLinux())
            return;

        var path = File("snapshot.sock");
        using var stop = new CancellationTokenSource();
        var server = SnapshotSocket.ServeAsync(path, () => "{\"estado\":\"Ok\"}", stop.Token);
        var me = SnapshotSocket.FindUid(Environment.UserName)!.Value;

        Assert.Equal("{\"estado\":\"Ok\"}", await SnapshotSocket.ReadAsync(path, me, TimeSpan.FromSeconds(5)));
        Assert.Null(await SnapshotSocket.ReadAsync(path, me + 1, TimeSpan.FromSeconds(5)));
        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite
                | UnixFileMode.OtherRead | UnixFileMode.OtherWrite,
            System.IO.File.GetUnixFileMode(path));

        // Lo que envía un cliente se ignora: el servicio no acepta órdenes.
        using (var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
        {
            await client.ConnectAsync(new UnixDomainSocketEndPoint(path));
            await client.SendAsync("--forget-disk x\n"u8.ToArray());
        }

        Assert.Equal("{\"estado\":\"Ok\"}", await SnapshotSocket.ReadAsync(path, me, TimeSpan.FromSeconds(5)));
        await stop.CancelAsync();
        await server.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    [Fact]
    public void SmartctlLog_ExplainsEachProblem_WithoutSerialNumbers()
    {
        const string incomplete = """
            { "smartctl": { "exit_status": 4, "messages": [ { "string": "Read SMART Data failed: Operation not permitted", "severity": "error" } ] },
              "model_name": "MODELO", "serial_number": "SERIE-SECRETA" }
            """;

        Assert.Null(SmartLog.Describe(new(new("/dev/sda", "sat"), SmartctlOutcome.Read, """{ "smartctl": { "exit_status": 0 } }""")));
        Assert.Equal(
            "smartctl /dev/sda (sat): Read, código 4: Read SMART Data failed: Operation not permitted",
            SmartLog.Describe(new(new("/dev/sda", "sat"), SmartctlOutcome.Read, incomplete)));
        Assert.Equal("smartctl /dev/sdb (sat): Failed", SmartLog.Describe(new(new("/dev/sdb", "sat"), SmartctlOutcome.Failed, null)));
        Assert.DoesNotContain("SERIE", SmartLog.Describe(new(new("/dev/sda", "sat"), SmartctlOutcome.Read, incomplete)));
    }

    [LinuxFact]
    public async Task Socket_Missing_IsNull() =>
        Assert.Null(await SnapshotSocket.ReadAsync(File("no-existe.sock"), 0, TimeSpan.FromSeconds(1)));
}
