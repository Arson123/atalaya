using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Atalaya.Console;
using Atalaya.Core.Redfish;

if (!OperatingSystem.IsLinux())
{
    Console.Error.WriteLine("La consola central solo funciona en Linux.");
    return 2;
}

return args switch
{
    [] => Run(),
    ["--create-certificate", var ip] => AsRoot(() => CreateCertificate(ip)),
    ["--show-certificate"] => ShowCertificate(),
    ["--add-agent", var name, "--lote", var lote] => AsServiceUser(() => AddAgent(name, lote)),
    ["--revoke-agent", var name] => AsServiceUser(() => Revoke(name)),
    ["--list-agents"] => AsServiceUser(() => Report(["--by", "agents"])),
    ["--report", .. var options] => AsServiceUser(() => Report(options)),
    _ => ShowUsage(),
};

int Run()
{
    var settings = JsonSerializer.Deserialize<ConsolePaths.Settings>(
        File.ReadAllText(ConsolePaths.Config), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })
        ?? throw new InvalidDataException("La configuración de la consola está vacía.");
    using var certificate = X509Certificate2.CreateFromPemFile(ConsolePaths.Certificate, ConsolePaths.Key);
    using var store = new ConsoleStore(ConsolePaths.Database);
    var app = ConsoleServer.Build(store, certificate, IPAddress.Parse(settings.Listen), settings.Port, () => DateTimeOffset.UtcNow);
    app.Run();
    return 0;
}

int CreateCertificate(string ip)
{
    if (!IPAddress.TryParse(ip, out var address))
        return Fail("Indica la dirección IP con la que los equipos se conectarán a la consola.");
    if (File.Exists(ConsolePaths.Certificate) || File.Exists(ConsolePaths.Key))
        return Fail($"Ya existe un certificado en {Path.GetDirectoryName(ConsolePaths.Certificate)}. Bórralo antes si quieres crear otro: los equipos tendrán que guardar la huella nueva.");

    using var key = RSA.Create(3072);
    var request = new CertificateRequest($"CN=atalaya-console {address}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    var names = new SubjectAlternativeNameBuilder();
    names.AddIpAddress(address);
    request.CertificateExtensions.Add(names.Build());
    request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
    using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));

    File.WriteAllText(ConsolePaths.Key, key.ExportPkcs8PrivateKeyPem());
    File.SetUnixFileMode(ConsolePaths.Key, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
    // Solo root y el servicio de la consola pueden leer la clave privada.
    Process.Start("/usr/bin/chgrp", [ConsolePaths.ServiceUser, ConsolePaths.Key])?.WaitForExit();
    File.WriteAllText(ConsolePaths.Certificate, certificate.ExportCertificatePem());
    return ShowCertificate();
}

int ShowCertificate()
{
    if (!File.Exists(ConsolePaths.Certificate))
        return Fail("No hay ningún certificado. Créalo con --create-certificate <IP>.");

    using var certificate = X509Certificate2.CreateFromPem(File.ReadAllText(ConsolePaths.Certificate));
    Console.WriteLine($"Huella SHA-256 del certificado de la consola: {CertificatePin.Format(SHA256.HashData(certificate.RawData))}");
    Console.WriteLine("En cada equipo: atalaya --set-console https://<IP>:<puerto> <huella>");
    return 0;
}

int AddAgent(string name, string lote)
{
    using var store = new ConsoleStore(ConsolePaths.Database);
    try
    {
        var token = store.AddAgent(name, lote, DateTimeOffset.UtcNow);
        Console.WriteLine($"Equipo «{name}» dado de alta en el lote «{lote}».");
        Console.WriteLine("Token (solo se muestra ahora; guárdalo en el equipo con --set-console-token):");
        Console.WriteLine(token);
        return 0;
    }
    catch (Exception e) when (e is ArgumentException or InvalidOperationException)
    {
        return Fail(e.Message);
    }
}

int Revoke(string name)
{
    using var store = new ConsoleStore(ConsolePaths.Database);
    return store.Revoke(name)
        ? Ok($"Token de «{name}» revocado: la consola ya no acepta sus envíos.")
        : Fail($"No hay ningún equipo activo llamado «{name}».");
}

int Report(string[] options)
{
    if (ConsoleCommands.ParseReport(options) is not var (by, format))
        return Fail("Usa: --report [--by agents|model|firmware|lote] [--format text|csv|json]");

    using var store = new ConsoleStore(ConsolePaths.Database);
    Console.Write(ConsoleReport.Build(store.Agents(), by, DateTimeOffset.UtcNow, format));
    return 0;
}

int AsRoot(Func<int> command) =>
    Environment.UserName == "root" ? command() : Fail("Este comando necesita permisos de administrador: usa sudo.");

// La base de datos es del servicio: los comandos la usan con su cuenta para no cambiar sus permisos.
int AsServiceUser(Func<int> command)
{
    if (Environment.UserName == ConsolePaths.ServiceUser)
        return command();
    if (Environment.UserName != "root")
        return Fail("Este comando necesita permisos de administrador: usa sudo.");

    using var process = Process.Start(new ProcessStartInfo(
        "/usr/sbin/runuser", ["-u", ConsolePaths.ServiceUser, "--", Environment.ProcessPath!, .. args])
    {
        UseShellExecute = false,
    })!;
    process.WaitForExit();
    return process.ExitCode;
}

static int Ok(string message)
{
    Console.WriteLine(message);
    return 0;
}

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}

static int ShowUsage()
{
    Console.Error.WriteLine(
        """
        Consola central de Atalaya. Comandos para administradores (con sudo):
          atalaya-console --create-certificate <IP>          Crea el certificado TLS de la consola.
          atalaya-console --show-certificate                 Muestra su huella, para configurar los equipos.
          atalaya-console --add-agent <nombre> --lote <lote> Da de alta un equipo y muestra su token una vez.
          atalaya-console --revoke-agent <nombre>            Revoca el token de un equipo.
          atalaya-console --list-agents                      Equipos, lote, estado y último envío.
          atalaya-console --report [--by agents|model|firmware|lote] [--format text|csv|json]
        """);
    return 2;
}
