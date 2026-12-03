using System.Diagnostics;
using System.Text;
using Atalaya.Core;
using Atalaya.Linux;

namespace Atalaya.Service.Linux;

/// <summary>
/// BMC y consola central: los secretos se cifran con systemd-creds y solo el servicio que los usa los recibe
/// descifrados. Cada uno de esos servicios solo tiene red hacia la IP configurada.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
internal static class BmcCommands
{
    private const string SystemdCreds = "/usr/bin/systemd-creds";
    private const string Systemctl = "/usr/bin/systemctl";
    private const string BmcService = "atalaya-bmc.service";
    private const string UplinkService = "atalaya-uplink.service";

    public static int SetCredential()
    {
        var (credential, problem) = BmcCredentialPrompt.ReadFromConsole();
        if (credential is null)
            return Fail($"No se guardó la credencial: {problem}.");

        var plain = credential.ToBytes();
        if (Encrypt("bmc", plain) is { } error)
            return Fail(error);

        // La credencial se carga al iniciar el servicio, que antes no podía arrancar sin ella.
        Run(Systemctl, ["restart", BmcService]);
        Console.WriteLine("Credencial del BMC guardada y cifrada.");
        return 0;
    }

    public static int SetConsoleToken()
    {
        var token = BmcCredentialPrompt.ReadHiddenLine("Token de la consola (no se muestra): ")?.Trim();
        if (token is null || !ConsoleToken.IsValid(token))
            return Fail("No se guardó el token: no tiene el formato que da la consola (--add-agent).");

        if (Encrypt("console", Encoding.UTF8.GetBytes(token)) is { } error)
            return Fail(error);

        Run(Systemctl, ["restart", UplinkService]);
        Console.WriteLine("Token de la consola guardado y cifrado.");
        return 0;
    }

    /// <summary>Guarda el BMC y limita la red de su servicio a su IP; con null deja de leerlo.</summary>
    public static int SetBmc(string? url, string? fingerprint)
    {
        var settings = url is null ? null : new BmcSettings(url, fingerprint!);
        if (BmcConfigFile.Update(LinuxPaths.Config, settings, LinuxRules.RequiredMetrics) is { } problem)
            return Fail($"No se cambió la configuración: {problem}");

        AllowOnly(BmcService, settings?.Host);
        // El servicio principal solo lee la configuración al arrancar.
        Run(Systemctl, ["try-restart", "atalaya.service"]);
        Console.WriteLine(settings is null
            ? "Atalaya deja de leer el BMC."
            : "BMC configurado. Guarda su credencial con --set-bmc-credential si aún no lo has hecho.");
        return 0;
    }

    /// <summary>Configura la consola central y limita la red del servicio de envío a su IP; con null deja de enviar.</summary>
    public static int SetConsole(string? url, string? fingerprint)
    {
        var settings = url is null ? null : new ConsoleSettings(url, fingerprint!);
        if (BmcConfigFile.UpdateConsole(LinuxPaths.Config, settings, LinuxRules.RequiredMetrics) is { } problem)
            return Fail($"No se cambió la configuración: {problem}");
        if (settings is null)
            File.Delete(LinuxSecret.EncryptedPath("console"));

        AllowOnly(UplinkService, settings?.Host);
        Console.WriteLine(settings is null
            ? "Atalaya deja de enviar su estado a la consola central."
            : "Consola configurada. Guarda el token de este equipo con --set-console-token si aún no lo has hecho.");
        return 0;
    }

    public static int ForgetCredential()
    {
        File.Delete(LinuxBmcSecret.EncryptedPath);
        Run(Systemctl, ["stop", BmcService]);
        Console.WriteLine("Credencial del BMC borrada.");
        return 0;
    }

    /// <summary>Cifra el secreto con argumentos fijos y sin shell: solo viaja por la entrada estándar.</summary>
    private static string? Encrypt(string name, byte[] plain)
    {
        var path = LinuxSecret.EncryptedPath(name);
        Directory.CreateDirectory(
            Path.GetDirectoryName(path)!, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            using var process = Process.Start(new ProcessStartInfo(SystemdCreds, LinuxSecret.EncryptArguments(name))
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
            });
            if (process is null)
                return "No se pudo ejecutar systemd-creds.";

            process.StandardInput.BaseStream.Write(plain);
            process.StandardInput.Close();
            if (!process.WaitForExit(TimeSpan.FromSeconds(30)) || process.ExitCode != 0)
                return "systemd-creds no pudo cifrarlo. No se ha guardado.";
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return "No se encontró systemd-creds. Hace falta systemd 250 o posterior.";
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(plain);
        }

        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return null;
    }

    /// <summary>Solo la IP indicada: el resto de la red sigue bloqueada por IPAddressDeny=any en la unidad.</summary>
    private static void AllowOnly(string service, string? host)
    {
        var file = $"/etc/systemd/system/{service}.d/address.conf";
        if (host is null)
        {
            File.Delete(file);
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, $"[Service]\nIPAddressAllow={host}\n");
        }

        Run(Systemctl, ["daemon-reload"]);
        // Sin su secreto, la unidad no arranca y restart no hace nada.
        Run(Systemctl, [host is null ? "stop" : "restart", service]);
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
