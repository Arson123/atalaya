using System.Text.Json;
using Atalaya.Core;
using Atalaya.Linux;

namespace Atalaya.Tests;

public sealed class RasdaemonTests
{
    private const string Invocation = "invocacion-actual";
    private const string Active = "ActiveState=active\nInvocationID=invocacion-actual\n";
    private const long Microseconds = 1_782_820_800_000_000;

    private static readonly DateTimeOffset Time = DateTimeOffset.UnixEpoch.AddTicks(Microseconds * 10);

    /// <summary>Entrada del registro con los campos que pide Atalaya.</summary>
    private static string Entry(
        object? message,
        string unit = "rasdaemon.service",
        string uid = "0",
        string transport = "stdout",
        string invocation = Invocation,
        long microseconds = Microseconds) => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["__CURSOR"] = "s=1",
        ["__REALTIME_TIMESTAMP"] = $"{microseconds}",
        ["MESSAGE"] = message,
        ["_SYSTEMD_UNIT"] = unit,
        ["_UID"] = uid,
        ["_TRANSPORT"] = transport,
        ["_SYSTEMD_INVOCATION_ID"] = invocation,
    });

    /// <summary>Mensaje con el formato de las versiones 0.8.0 y 1.0.1 de rasdaemon.</summary>
    private static string Mce(string status, string cpuType = "Intel generic architectural MCA") =>
        $"          <idle>-0     [003]     0.000000 mce_record 2026-06-30 12:00:00 +0000 bank=4, status= {status}, "
        + $"Internal parity error, mci=Error_overflow Corrected_error, cpu_type= {cpuType}, cpu= 3, socketid= 0, "
        + "mcgstatus= 0, mcgcap= c09, apicid= 6";

    private static string Journal(params string[] entries) => string.Join('\n', entries) + "\n";

    private static RasdaemonInput Parse(params string[] entries) => Rasdaemon.Parse(Active, Journal(entries));

    private static MachineCheckKind Kind(string message) => Assert.Single(Parse(Entry(message)).Events!).Kind;

    [Theory]
    [InlineData("9c00004001010091", MachineCheckKind.Corrected)]
    [InlineData("bd80000000100134", MachineCheckKind.Uncorrected)]
    [InlineData("1c00004001010091", MachineCheckKind.Unreadable)]
    [InlineData("8c00104001010091", MachineCheckKind.Corrected)]
    public void IntelStatus_DecidesTheKind(string status, MachineCheckKind expected) =>
        Assert.Equal(expected, Kind(Mce(status)));

    [Theory]
    [InlineData("AMD Scalable MCA")]
    [InlineData("AMD K8 and derivates")]
    [InlineData("Hygon Family 18h Moksha")]
    public void AmdDeferredError_IsUncorrected(string cpuType) =>
        Assert.Equal(MachineCheckKind.Uncorrected, Kind(Mce("8c00104001010091", cpuType)));

    [Theory]
    [InlineData("bank=4, status= , cpu_type= Intel")]
    [InlineData("status= 9c00004001010091")]
    [InlineData("status= zz00004001010091, cpu_type= Intel")]
    [InlineData("status= 19c00004001010091, cpu_type= Intel")]
    public void MceWithUnreadableData_IsUnreadableNotIgnored(string details) =>
        Assert.Equal(
            MachineCheckKind.Unreadable,
            Kind($"  <idle>-0 [003] 0.000000 mce_record 2026-06-30 12:00:00 +0000 {details}"));

    [Fact]
    public void Event_UsesTheJournalTime()
    {
        var input = Parse(Entry(Mce("9c00004001010091")));

        Assert.Equal([new MachineCheckEvent(Time, MachineCheckKind.Corrected)], input.Events!);
    }

    [Fact]
    public void MessageAsBytes_IsDecoded()
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(Mce("bd80000000100134")).Select(b => (int)b).ToArray();

        Assert.Equal(MachineCheckKind.Uncorrected, Kind2(Entry(bytes)));

        static MachineCheckKind Kind2(string entry) => Assert.Single(Parse(entry).Events!).Kind;
    }

    [Fact]
    public void OnlyTrustedRasdaemonOutput_Counts()
    {
        var message = Mce("bd80000000100134");

        var input = Parse(
            Entry(message, unit: "otro.service"),
            Entry(message, uid: "1000"),
            Entry(message, transport: "journal"),
            Entry(message, transport: "syslog"),
            Entry("  kworker-1 [000] 0.0 mc_event 2026-06-30 1 Uncorrected error: (mc: 0)"),
            Entry("rasdaemon: Listening to events for cpus 0 to 3"),
            // Mensajes reales del arranque de rasdaemon 0.8.0 en Ubuntu 24.04.
            Entry("rasdaemon: Recording mce_record events"),
            Entry("rasdaemon: mce:mce_record event enabled"),
            Entry("rasdaemon: Enabled event mce:mce_record"));

        Assert.Empty(input.Events!);
    }

    [Theory]
    [InlineData("{no es json")]
    [InlineData("[]")]
    [InlineData("{\"MESSAGE\":null,\"_SYSTEMD_UNIT\":\"rasdaemon.service\",\"_UID\":\"0\",\"_TRANSPORT\":\"stdout\",\"__REALTIME_TIMESTAMP\":\"1\"}")]
    [InlineData("{\"MESSAGE\":\" mce_record x\",\"_SYSTEMD_UNIT\":\"rasdaemon.service\",\"_UID\":\"0\",\"_TRANSPORT\":\"stdout\",\"__REALTIME_TIMESTAMP\":\"x\"}")]
    public void DamagedJournal_IsFailureNotEmpty(string line) => Assert.Null(Rasdaemon.Parse(Active, line).Events);

    [Fact]
    public void EmptyJournal_HasNoEvents() => Assert.Empty(Rasdaemon.Parse(Active, "").Events!);

    [Theory]
    [InlineData(null, null)]
    [InlineData("ActiveState=inactive\nInvocationID=\n", null)]
    [InlineData("ActiveState=active\nInvocationID=\n", null)]
    [InlineData("ActiveState=failed\nInvocationID=x\n", null)]
    [InlineData("InvocationID=x\nActiveState=active\n", "x")]
    public void InvocationId_OnlyIfTheServiceIsActive(string? state, string? expected) =>
        Assert.Equal(expected, Rasdaemon.Parse(state, "").InvocationId);

    [Fact]
    public void Confirmation_ComesFromTheCurrentStart()
    {
        const string listening = "rasdaemon: Listening to events for cpus 0 to 3";
        const string failure = "rasdaemon: Can't get traces from mce:mce_record";

        Assert.True(Parse(Entry(listening)).ConfirmsMce);
        Assert.True(Parse(Entry(listening, transport: "syslog")).ConfirmsMce);
        Assert.Null(Parse(Entry(listening, invocation: "anterior")).ConfirmsMce);
        Assert.Null(Parse(Entry(listening, uid: "1000")).ConfirmsMce);
        Assert.False(Parse(Entry(listening), Entry(failure)).ConfirmsMce);
        Assert.False(Parse(Entry("rasdaemon: Can't register mce handler"), Entry(listening)).ConfirmsMce);
        Assert.Null(Rasdaemon.Parse(Active, null).ConfirmsMce);
        Assert.Null(Rasdaemon.Parse(Active, null).Events);
    }

    [Fact]
    public void Watcher_ReportsEachEntryAndFailure()
    {
        var (program, arguments) = OperatingSystem.IsWindows()
            ? (Path.Combine(Environment.SystemDirectory, "cmd.exe"), new[] { "/c", "echo a& echo b" })
            : ("/bin/sh", new[] { "-c", "echo a; echo b" });
        var entries = 0;
        using var failed = new ManualResetEventSlim();

        using var watcher = JournalWatcher.TryStart(
            program, arguments, () => Interlocked.Increment(ref entries), failed.Set);

        Assert.NotNull(watcher);
        Assert.True(failed.Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal(2, entries);
    }

    [Fact]
    public void Watcher_ClosedOnPurpose_IsNotAFailure()
    {
        var (program, arguments) = OperatingSystem.IsWindows()
            ? (Path.Combine(Environment.SystemDirectory, "ping.exe"), new[] { "-n", "30", "127.0.0.1" })
            : ("/bin/sleep", new[] { "30" });
        using var failed = new ManualResetEventSlim();

        var watcher = JournalWatcher.TryStart(program, arguments, () => { }, failed.Set);
        Assert.NotNull(watcher);
        watcher.Dispose();

        Assert.False(failed.Wait(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void Watcher_MissingProgram_IsFailure() =>
        Assert.Null(JournalWatcher.TryStart(
            Path.Combine(Path.GetTempPath(), $"no-existe-{Guid.NewGuid():N}"), [], () => { }, () => { }));

    [LinuxFact]
    public async Task RealSystem_CanBeReadWithoutErrors()
    {
        // En GitHub se instala rasdaemon solo en la máquina temporal; en otro equipo se comprueba que no falla.
        var input = await Rasdaemon.ReadAsync(CancellationToken.None);
        using var watcher = JournalWatcher.TryStart(() => { }, () => { });

        Assert.NotNull(watcher);
        if (Environment.GetEnvironmentVariable("ATALAYA_RASDAEMON") == "1")
        {
            Assert.NotNull(input.InvocationId);
            Assert.NotNull(input.Events);
            Assert.True(input.ConfirmsMce is not null, "rasdaemon no indicó si escucha los MCE.");
            // La máquina de prueba no tiene errores: los mensajes de arranque no pueden contar como errores.
            Assert.DoesNotContain(input.Events!, e => e.Kind == MachineCheckKind.Unreadable);
        }
    }
}
