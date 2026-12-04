using Atalaya.Core.Redfish;
using Atalaya.Core;
using Atalaya.Core.Active;
using System.Diagnostics;
using Atalaya.Service.Linux;
using Atalaya.Linux;

if (!OperatingSystem.IsLinux())
{
    Console.Error.WriteLine("Este programa solo funciona en Linux.");
    return 2;
}

return args switch
{
    [] => await Service.RunCollectorAsync(),
    ["--reader"] => await Service.RunReaderAsync(),
    ["--bmc"] => await Service.RunBmcAsync(),
    ["--uplink"] => await Service.RunUplinkAsync(),
    ["--plugin", var name] => Plugins.Run(name),
    ["--status"] => await Status.ShowAsync(),
    ["--usage"] => await Status.ShowUsageAsync(),
    ["--memory-test", var result, var date] => AsServiceUser(() => AdminCommands.RegisterMemoryTest(result, date)),
    ["--accept-memory"] => AsServiceUser(AdminCommands.AcceptMemory),
    ["--missing-disks"] => AsServiceUser(AdminCommands.ShowMissingDisks),
    ["--forget-disk", var id] => AsServiceUser(() => AdminCommands.ForgetDisk(id)),
    ["--set-bmc-credential"] => AsRoot(BmcCommands.SetCredential),
    ["--forget-bmc-credential"] => AsRoot(BmcCommands.ForgetCredential),
    ["--set-bmc", var url, var fingerprint] => AsRoot(() => BmcCommands.SetBmc(url, fingerprint)),
    ["--forget-bmc"] => AsRoot(() => BmcCommands.SetBmc(null, null)),
    ["--show-bmc-certificate", var url] => BmcCertificate.Show(url),
    ["--show-certificate", var url] => BmcCertificate.Show(url),
    ["--set-console", var url, var fingerprint] => AsRoot(() => BmcCommands.SetConsole(url, fingerprint)),
    ["--forget-console"] => AsRoot(() => BmcCommands.SetConsole(null, null)),
    ["--set-console-token"] => AsRoot(BmcCommands.SetConsoleToken),
    ["--run-test", .. var test] => Environment.UserName == "root" ? await ActiveTestCommand.RunAsync(
        test, ActiveTests(), ActiveTestSettings(), Environment.GetEnvironmentVariable("SUDO_USER") ?? Environment.UserName,
        LinuxPaths.ActiveTestLog, LinuxPaths.ActiveTestLock, GiveToServiceUser) : AsRoot(() => 0),
    ["--cancel-test", .. var test] => Environment.UserName == "root" ? await ActiveTestCommand.CancelAsync(
        test, ActiveTests(), Environment.GetEnvironmentVariable("SUDO_USER") ?? Environment.UserName,
        LinuxPaths.ActiveTestLog, GiveToServiceUser) : AsRoot(() => 0),
    // Sin reiniciar nada: explica cómo arrancar Memtest86+ y registrar su resultado.
    ["--offline-diagnostic", .. var diagnostic] => Environment.UserName == "root" ? await ActiveTestCommand.OfflineDiagnosticAsync(
        diagnostic, OfflineDiagnostic.Memory(TimeSpan.FromHours(2), _ => Task.FromResult(OfflineDiagnostic.LinuxInstructions)),
        ActiveTestSettings(), ReadSnapshotAsync, Environment.GetEnvironmentVariable("SUDO_USER") ?? Environment.UserName,
        LinuxPaths.ActiveTestLog, LinuxPaths.ActiveTestLock, GiveToServiceUser) : AsRoot(() => 0),
    // Lo lanza cada hora atalaya-active-tests.timer.
    ["--run-scheduled-tests"] => Environment.UserName == "root" ? await ActiveTestCommand.RunScheduledAsync(
        ActiveTests(), ActiveTestSettings(), LinuxComponents.ReadAcPower(), LinuxPaths.ActiveTestLog,
        LinuxPaths.ActiveTestLock, GiveToServiceUser) : AsRoot(() => 0),
    _ => ShowUsage(),
};

static IReadOnlyList<ActiveTestDefinition> ActiveTests() =>
[
    .. ActiveTestCatalog.Create(LinuxPaths.Smartctl, detectSata: true),
    .. new GpuDiagnostic(LinuxPaths.Dcgmi, Nvml.IsIdle).Definitions,
];

// El mismo canal de solo lectura que usa la app.
static async Task<MachineSnapshot?> ReadSnapshotAsync() =>
    SnapshotSocket.FindUid(LinuxPaths.ServiceUser) is { } uid
    && await SnapshotSocket.ReadAsync(LinuxPaths.Socket, uid, TimeSpan.FromSeconds(5)) is { } json
        ? MachineSnapshot.Parse(json)
        : null;

static ActiveTestSettings? ActiveTestSettings() =>
    AtalayaConfig.Parse(File.ReadAllText(LinuxPaths.Config), LinuxRules.RequiredMetrics).ActiveTests;

// El registro y el bloqueo quedan a nombre de la cuenta del servicio, para no cambiar los permisos de su carpeta.
static void GiveToServiceUser(string path) =>
    Process.Start(new ProcessStartInfo(
        "/usr/bin/chown",
        [
            $"{LinuxPaths.ServiceUser}:{LinuxPaths.ServiceUser}", path,
            .. File.Exists(LinuxPaths.ActiveTestLock) ? [LinuxPaths.ActiveTestLock] : Array.Empty<string>(),
        ])
    {
        UseShellExecute = false,
    })?.WaitForExit();

int AsRoot(Func<int> command)
{
    if (Environment.UserName == "root")
        return command();
    Console.Error.WriteLine("Este comando necesita permisos de administrador: usa sudo.");
    return 1;
}

// Los comandos que cambian el historial se ejecutan con la cuenta del servicio, para no cambiar sus permisos.
int AsServiceUser(Func<int> command)
{
    if (Environment.UserName == LinuxPaths.ServiceUser)
        return command();
    if (Environment.UserName != "root")
    {
        Console.Error.WriteLine("Este comando necesita permisos de administrador: usa sudo.");
        return 1;
    }

    using var process = Process.Start(new ProcessStartInfo(
        "/usr/sbin/runuser", ["-u", LinuxPaths.ServiceUser, "--", Environment.ProcessPath!, .. args])
    {
        UseShellExecute = false,
    })!;
    process.WaitForExit();
    return process.ExitCode;
}

static int ShowUsage()
{
    Console.Error.WriteLine(
        """
        Uso:
          atalaya --status                                Muestra el estado del equipo.
          atalaya --usage                                 Muestra el consumo de los servicios.
        Comandos para administradores (con sudo):
          atalaya --memory-test passed|failed AAAA-MM-DD  Registra el resultado de Memtest86+ o MemTest86.
          atalaya --accept-memory                         Acepta los módulos de RAM actuales como referencia.
          atalaya --missing-disks                         Muestra los discos conocidos que ya no están.
          atalaya --forget-disk <ID>                      Deja de esperar un disco que se retiró.
          atalaya --set-bmc-credential                    Guarda cifrados el usuario y la contraseña del BMC.
          atalaya --forget-bmc-credential                 Borra la credencial del BMC.
          atalaya --show-bmc-certificate <https://IP>     Muestra la huella del certificado del BMC.
          atalaya --set-bmc <https://IP> <huella>         Configura el BMC que se lee por Redfish.
          atalaya --forget-bmc                            Deja de leer el BMC.
          atalaya --show-certificate <https://IP[:puerto]>  Muestra la huella del certificado de la consola o del BMC.
          atalaya --set-console <https://IP:puerto> <huella>  Envía el estado a la consola central.
          atalaya --set-console-token                     Guarda cifrado el token de este equipo (no se muestra).
          atalaya --forget-console                        Deja de enviar el estado a la consola.
          atalaya --run-test <prueba> [destino] [--scheduled]  Ejecuta una prueba activa, si está activada y permitida.
          atalaya --cancel-test <prueba> [destino]        Detiene una prueba activa, también en el hardware.
          atalaya --run-scheduled-tests                   Ejecuta el autotest SMART que toque, si cabe en la ventana.
          atalaya --offline-diagnostic memory [--case <texto>]  Explica cómo probar la RAM, si hay síntomas o un caso.
        """);
    return 2;
}
