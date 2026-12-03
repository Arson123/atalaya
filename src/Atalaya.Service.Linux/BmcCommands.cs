using System.Diagnostics;
using Atalaya.Core;
using Atalaya.Linux;

namespace Atalaya.Service.Linux;

/// <summary>Credencial del BMC: se cifra con systemd-creds y solo atalaya-bmc.service la recibe descifrada.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
internal static class BmcCommands
{
    private const string SystemdCreds = "/usr/bin/systemd-creds";
    private const string Systemctl = "/usr/bin/systemctl";
    private const string Service = "atalaya-bmc.service";
    private const string AddressFile = "/etc/systemd/system/atalaya-bmc.service.d/bmc.conf";

    public static int SetCredential()
    {
        var (credential, problem) = BmcCredentialPrompt.ReadFromConsole();
        if (credential is null)
            return Fail($"No se guardó la credencial: {problem}.");

        var folder = Path.GetDirectoryName(LinuxBmcSecret.EncryptedPath)!;
        Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var plain = credential.ToBytes();
        try
        {
            // Sin shell y con argumentos fijos: la credencial solo viaja por la entrada estándar.
            using var process = Process.Start(new ProcessStartInfo(SystemdCreds, LinuxBmcSecret.EncryptArguments)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
            });
            if (process is null)
                return Fail("No se pudo ejecutar systemd-creds.");

            process.StandardInput.BaseStream.Write(plain);
            process.StandardInput.Close();
            if (!process.WaitForExit(TimeSpan.FromSeconds(30)) || process.ExitCode != 0)
                return Fail("systemd-creds no pudo cifrar la credencial. No se ha guardado.");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return Fail("No se encontró systemd-creds. Hace falta systemd 250 o posterior.");
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(plain);
        }

        File.SetUnixFileMode(LinuxBmcSecret.EncryptedPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        // La credencial se carga al iniciar el servicio, que antes no podía arrancar sin ella.
        Run(Systemctl, ["restart", Service]);
        Console.WriteLine("Credencial del BMC guardada y cifrada.");
        return 0;
    }

    /// <summary>Guarda el BMC y limita la red del servicio a su IP; con null deja de leerlo.</summary>
    public static int SetBmc(string? url, string? fingerprint)
    {
        var settings = url is null ? null : new BmcSettings(url, fingerprint!);
        if (BmcConfigFile.Update(LinuxPaths.Config, settings, LinuxRules.RequiredMetrics) is { } problem)
            return Fail($"No se cambió la configuración: {problem}");

        if (settings is null)
        {
            File.Delete(AddressFile);
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(AddressFile)!);
            // Solo la IP del BMC: el resto de la red sigue bloqueada por IPAddressDeny=any en la unidad.
            File.WriteAllText(AddressFile, $"[Service]\nIPAddressAllow={settings.Host}\n");
        }

        Run(Systemctl, ["daemon-reload"]);
        // Sin credencial, la unidad no arranca y restart no hace nada.
        Run(Systemctl, [settings is null ? "stop" : "restart", Service]);
        // El servicio principal solo lee la configuración al arrancar.
        Run(Systemctl, ["try-restart", "atalaya.service"]);
        Console.WriteLine(settings is null
            ? "Atalaya deja de leer el BMC."
            : "BMC configurado. Guarda su credencial con --set-bmc-credential si aún no lo has hecho.");
        return 0;
    }

    public static int ForgetCredential()
    {
        File.Delete(LinuxBmcSecret.EncryptedPath);
        Run(Systemctl, ["stop", Service]);
        Console.WriteLine("Credencial del BMC borrada.");
        return 0;
    }

    private static void Run(string program, string[] arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false });
            process?.WaitForExit(TimeSpan.FromSeconds(60));
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Sin systemd no hay servicio que reiniciar.
        }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
