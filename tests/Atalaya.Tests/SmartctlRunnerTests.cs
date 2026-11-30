using System.Diagnostics;
using Atalaya.Core;

namespace Atalaya.Tests;

public class SmartctlRunnerTests
{
    private static readonly string System32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
    private static readonly string Cmd = Path.Combine(System32, "cmd.exe");
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public void ReadArguments_AreFixedAndAvoidWakingDisks() =>
        // Sin -d, la detección del tipo podría despertar el disco; el 3 distingue el reposo de un fallo (2).
        Assert.Equal(
            ["-j", "-a", "-n", "standby,3", "-d", "ata", "/dev/sda"],
            SmartctlRunner.ReadArguments(new SmartctlDevice("/dev/sda", "ata")));

    [Theory]
    [InlineData(0, SmartctlOutcome.Read)]
    [InlineData(4, SmartctlOutcome.Read)]    // Falló alguna consulta, pero el resto es válido
    [InlineData(8, SmartctlOutcome.Read)]    // El disco indica que está fallando
    [InlineData(64, SmartctlOutcome.Read)]   // Hay errores en el registro
    [InlineData(1, SmartctlOutcome.Failed)]  // Argumentos no válidos
    [InlineData(2, SmartctlOutcome.Failed)]  // No se pudo abrir el disco
    [InlineData(6, SmartctlOutcome.Failed)]
    [InlineData(3, SmartctlOutcome.Failed)]  // 1 + 2: sin el mensaje de reposo, son dos errores
    [InlineData(-1, SmartctlOutcome.Failed)]
    public void ExitCode_IsInterpretedAsBitMask(int exitCode, SmartctlOutcome expected) =>
        Assert.Equal(expected, SmartctlRunner.Classify(new ProcessResult(exitCode, "{}")));

    [Theory]
    [InlineData(3, "Device is in STANDBY (OS) mode, exit(3)", SmartctlOutcome.Standby)]
    [InlineData(3, "Device is in STANDBY mode, exit(3)", SmartctlOutcome.Standby)]
    [InlineData(3, "Device is in SLEEP mode, exit(3)", SmartctlOutcome.Standby)]
    [InlineData(3, "Device open failed", SmartctlOutcome.Failed)]
    [InlineData(3, "STANDBY check failed", SmartctlOutcome.Failed)]
    [InlineData(2, "Device is in STANDBY mode, exit(2)", SmartctlOutcome.Failed)]
    public void Standby_NeedsBothExitCodeAndMessage(int exitCode, string message, SmartctlOutcome expected)
    {
        var json = $$"""{ "smartctl": { "messages": [ { "string": "{{message}}", "severity": "information" } ] } }""";

        Assert.Equal(expected, SmartctlRunner.Classify(new ProcessResult(exitCode, json)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Device is in STANDBY mode")]
    [InlineData("[]")]
    [InlineData("""{ "smartctl": { "messages": "Device is in STANDBY mode" } }""")]
    [InlineData("""{ "smartctl": { "messages": [ "Device is in STANDBY mode", {} ] } }""")]
    public void Standby_WithInvalidOutput_IsFailure(string output) =>
        Assert.Equal(SmartctlOutcome.Failed, SmartctlRunner.Classify(new ProcessResult(3, output)));

    [Fact]
    public void CA01_NoProcessOrNoOutput_IsFailure()
    {
        Assert.Equal(SmartctlOutcome.Failed, SmartctlRunner.Classify(null));
        Assert.Equal(SmartctlOutcome.Failed, SmartctlRunner.Classify(new ProcessResult(0, " ")));
    }

    [Fact]
    public void Scan_ReturnsNameAndType()
    {
        var devices = SmartctlRunner.ParseScan("""
            { "devices": [ { "name": "/dev/sda", "type": "ata" }, { "name": "/dev/csmi0,1", "type": "usbjmicron,0" } ] }
            """);

        Assert.Equal([new("/dev/sda", "ata"), new("/dev/csmi0,1", "usbjmicron,0")], devices!);
        Assert.Empty(SmartctlRunner.ParseScan("""{ "devices": [] }""")!);
    }

    [Theory]
    [InlineData("")]
    [InlineData("no es JSON")]
    [InlineData("{}")]
    [InlineData("""{ "devices": [ {} ] }""")]
    [InlineData("""{ "devices": [ { "name": "/dev/sda" } ] }""")]
    [InlineData("""{ "devices": [ { "name": "--set=x", "type": "ata" } ] }""")]
    [InlineData("""{ "devices": [ { "name": "/dev/../x", "type": "ata" } ] }""")]
    [InlineData("""{ "devices": [ { "name": "/dev/sda & calc", "type": "ata" } ] }""")]
    [InlineData("""{ "devices": [ { "name": "/dev/sda", "type": "-s" } ] }""")]
    [InlineData("""{ "devices": [ { "name": "/dev/sda\n", "type": "ata" } ] }""")]
    // Un dispositivo no válido no se descarta en silencio: falla toda la lista.
    [InlineData("""{ "devices": [ { "name": "/dev/sda", "type": "ata" }, { "name": "x", "type": "ata" } ] }""")]
    public void Scan_WithInvalidData_IsFailureNotEmpty(string json) => Assert.Null(SmartctlRunner.ParseScan(json));

    [Fact]
    public async Task CA01_MissingProgram_IsFailure()
    {
        var missing = Path.Combine(System32, "atalaya-no-existe.exe");

        Assert.Null(await ProcessRunner.RunAsync(missing, [], Timeout));
        Assert.Null(await SmartctlRunner.ReadAllAsync(missing, Timeout));
    }

    [Fact]
    public async Task RelativePath_IsRejected() =>
        await Assert.ThrowsAsync<ArgumentException>(() => ProcessRunner.RunAsync("smartctl.exe", [], Timeout));

    [Fact]
    public async Task Process_ReturnsOutputAndExitCode()
    {
        var result = await ProcessRunner.RunAsync(Cmd, ["/d", "/c", "echo hola& exit 4"], Timeout);

        Assert.Equal(4, result!.ExitCode);
        Assert.Equal("hola", result.Output.Trim());
    }

    [Fact]
    public async Task CA07_HungProcess_IsStoppedAtTimeout()
    {
        var watch = Stopwatch.StartNew();

        var result = await ProcessRunner.RunAsync(
            Path.Combine(System32, "ping.exe"), ["-n", "30", "127.0.0.1"], TimeSpan.FromMilliseconds(500));

        Assert.Null(result);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Tardó {watch.Elapsed}");
    }

    [Fact]
    public async Task CA07_ProcessThatCannotBeClosed_IsNotStartedAgainUntilItEnds()
    {
        var marker = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}.txt");
        string[] arguments = ["/d", "/c", $"echo x>>{marker}& ping -n 5 127.0.0.1 >nul"];
        Task<ProcessResult?> Run(TimeSpan timeout) =>
            ProcessRunner.RunAsync(Cmd, arguments, timeout, 1000, stop: _ => { }, CancellationToken.None);
        int Starts() => File.ReadAllLines(marker).Length;

        try
        {
            Assert.Null(await Run(TimeSpan.FromSeconds(1)));
            Assert.Null(await Run(TimeSpan.FromSeconds(1)));
            Assert.Equal(1, Starts());

            // Otro comando distinto no se ve afectado.
            Assert.NotNull(await ProcessRunner.RunAsync(Cmd, ["/d", "/c", "echo ok"], Timeout));

            // Cuando termina el primero, se puede volver a ejecutar.
            ProcessResult? result = null;
            for (var i = 0; i < 20 && result is null; i++)
            {
                await Task.Delay(1000);
                result = await Run(TimeSpan.FromSeconds(20));
            }

            Assert.NotNull(result);
            Assert.Equal(2, Starts());
        }
        finally
        {
            File.Delete(marker);
        }
    }

    [Fact]
    public async Task ExcessiveOutput_IsRejected() =>
        Assert.Null(await ProcessRunner.RunAsync(
            Cmd, ["/d", "/c", "for /L %i in (1,1,200) do @echo 0123456789"], Timeout, maxCharacters: 100));
}
