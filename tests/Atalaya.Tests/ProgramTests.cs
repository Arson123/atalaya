using Atalaya.Core;
using Atalaya.Windows;

namespace Atalaya.Tests;

/// <summary>Pruebas con los programas reales y los permisos reales de Windows.</summary>
public class ProgramTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private static Task<ProcessResult?> Collector(params string[] arguments) =>
        ProcessRunner.RunAsync(Path.Combine(AppContext.BaseDirectory, "Atalaya.Collector.exe"), arguments, Timeout);

    private static async Task<bool> IsValid<T>(string plugin) =>
        await Collector("--plugin", plugin) is { ExitCode: 0 } result && PluginOutput.Parse<T>(result.Output) is not null;

    [Fact]
    public async Task EveryPlugin_ReturnsValidOutputInItsOwnProcess()
    {
        Assert.True(await IsValid<bool?>(PluginNames.Machine), PluginNames.Machine);
        Assert.True(await IsValid<MemoryInput>(PluginNames.Memory), PluginNames.Memory);
        Assert.True(await IsValid<List<NetworkAdapterInput>>(PluginNames.Network), PluginNames.Network);
        Assert.True(await IsValid<List<BatteryInput>>(PluginNames.Battery), PluginNames.Battery);
        Assert.True(await IsValid<GpuPluginResult>(PluginNames.Gpu), PluginNames.Gpu);
        Assert.True(await IsValid<List<WindowsDiskInput>>(PluginNames.Disks), PluginNames.Disks);
        Assert.True(await IsValid<List<RaidVolumeInput>>(PluginNames.Raid), PluginNames.Raid);
    }

    [Fact]
    public async Task SetBmcCredential_NeverTakesThePasswordAsAnArgument()
    {
        var result = await Collector("--set-bmc-credential", "S3cr3t-Atalaya");

        Assert.Equal(2, result?.ExitCode);
        Assert.DoesNotContain("S3cr3t", result?.Output ?? "");
    }

    [NotAdminFact]
    public async Task SetBmcCredential_WithoutAdmin_IsRejected()
    {
        // Las pruebas se ejecutan sin permisos de administrador.
        Assert.False(new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator));

        Assert.Equal(1, (await Collector("--set-bmc-credential"))?.ExitCode);
        Assert.Equal(1, (await Collector("--forget-bmc-credential"))?.ExitCode);
    }

    [NotAdminFact]
    public async Task ActiveTests_WithoutAdmin_AreRejected_BeforeReadingAnything()
    {
        var run = await Collector("--run-test", "smart-short", "--scheduled");
        var cancel = await Collector("--cancel-test", "smart-short");
        var scheduled = await Collector("--run-scheduled-tests");
        var offline = await Collector("--offline-diagnostic", "memory");

        Assert.Equal(1, run?.ExitCode);
        Assert.Equal(1, cancel?.ExitCode);
        Assert.Equal(1, scheduled?.ExitCode);
        Assert.Equal(1, offline?.ExitCode);
    }

    [Fact]
    public async Task ConsoleToken_IsNeverAnArgument_AndNeedsAdmin()
    {
        var token = ConsoleToken.Generate();
        var result = await Collector("--set-console-token", token);

        Assert.Equal(2, result?.ExitCode);
        Assert.DoesNotContain(token, result?.Output ?? "");
        Assert.Equal(1, (await Collector("--set-console-token"))?.ExitCode);
        Assert.Equal(1, (await Collector("--forget-console"))?.ExitCode);
    }

    [Fact]
    public async Task CA11_UnknownCommands_AreRejected()
    {
        string[][] commands =
            [["--plugin", "otro"], ["--plugin"], ["--test"], ["--selftest", "long"], ["--forget-disk"], ["smartctl"]];

        foreach (var command in commands)
            Assert.Equal(2, (await Collector(command))?.ExitCode);
    }

#if !DEBUG
    // Los errores se guardan en el registro de Windows con las rutas del código fuente.
    [Fact]
    public void ErrorsAndPrograms_DoNotRevealTheBuildFolder()
    {
        var error = Assert.Throws<InvalidDataException>(() => AtalayaConfig.Parse("")).ToString();
        Assert.Contains("/_/src/Atalaya.Core/AtalayaConfig.cs", error.Replace('\\', '/'));

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.DoesNotContain(profile, error, StringComparison.OrdinalIgnoreCase);

        var programs = Directory.GetFiles(AppContext.BaseDirectory, "Atalaya.*.dll");
        Assert.True(programs.Length >= 4, $"Solo se encontraron {programs.Length} archivos");
        Assert.All(programs, path => Assert.DoesNotContain(
            profile, System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(path)),
            StringComparison.OrdinalIgnoreCase));
    }
#endif

    [Fact]
    public void SystemProgram_IsProtected() =>
        Assert.True(FileProtection.IsProtected(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe")));

    [Fact]
    public void ProgramThatUserCanReplace_IsNotProtected()
    {
        var path = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}.exe");
        File.WriteAllText(path, "");
        try
        {
            Assert.False(FileProtection.IsProtected(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Las carpetas superiores al destino de un enlace no se revisan.
    [Fact]
    public async Task PathWithLink_IsDetected()
    {
        var root = Directory.CreateTempSubdirectory("atalaya-").FullName;
        var (target, link) = (Path.Combine(root, "destino"), Path.Combine(root, "enlace"));
        Directory.CreateDirectory(Path.Combine(target, "bin"));
        File.WriteAllText(Path.Combine(target, "bin", "smartctl.exe"), "");
        var cmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        try
        {
            var created = await ProcessRunner.RunAsync(cmd, ["/d", "/c", "mklink", "/J", link, target], Timeout);
            Assert.Equal(0, created?.ExitCode);

            Assert.False(FileProtection.HasLinks(Path.Combine(target, "bin", "smartctl.exe")));
            Assert.True(FileProtection.HasLinks(Path.Combine(link, "bin", "smartctl.exe")));
        }
        finally
        {
            // Primero se borra el enlace, para no seguirlo.
            if (Directory.Exists(link))
                Directory.Delete(link);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CA01_MissingOrRelativeProgram_IsNotProtected()
    {
        Assert.False(FileProtection.IsProtected(Path.Combine(AppContext.BaseDirectory, "no-existe.exe")));
        Assert.False(FileProtection.IsProtected("smartctl.exe"));
    }
}
