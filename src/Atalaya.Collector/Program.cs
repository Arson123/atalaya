using Atalaya.Core.Redfish;
using Atalaya.Collector;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

return args switch
{
    [] => RunService(),
    ["--bmc"] => RunBmcService(),
    ["--plugin", var name] => Plugins.Run(name),
    ["--accept-memory"] => AdminCommands.AcceptMemory(),
    ["--missing-disks"] => AdminCommands.ShowMissingDisks(),
    ["--forget-disk", var id] => AdminCommands.ForgetDisk(id),
    ["--usage"] => AdminCommands.ShowUsage(),
    ["--set-bmc-credential"] => AdminCommands.SetBmcCredential(),
    ["--forget-bmc-credential"] => AdminCommands.ForgetBmcCredential(),
    ["--set-bmc", var url, var fingerprint] => AdminCommands.SetBmc(url, fingerprint),
    ["--forget-bmc"] => AdminCommands.SetBmc(null, null),
    ["--show-bmc-certificate", var url] => AdminCommands.ShowBmcCertificate(url),
    _ => ShowUsage(),
};

static int RunService()
{
    // Con una ruta fija, no se carga la configuración de la carpeta desde la que se abre el programa.
    var builder = Host.CreateApplicationBuilder(
        new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
    builder.Services.AddWindowsService(options => options.ServiceName = "AtalayaCollector");
    builder.Services.AddHostedService<CollectorWorker>();
    builder.Build().Run();
    return 0;
}

static int RunBmcService()
{
    var builder = Host.CreateApplicationBuilder(
        new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
    builder.Services.AddWindowsService(options => options.ServiceName = "AtalayaBmc");
    builder.Services.AddHostedService<BmcWorker>();
    builder.Build().Run();
    return Environment.ExitCode;
}

static int ShowUsage()
{
    Console.Error.WriteLine(
        """
        Comandos para administradores:
          --accept-memory      Acepta los módulos de RAM actuales como referencia.
          --missing-disks      Muestra los discos conocidos que ya no están.
          --forget-disk <ID>   Deja de esperar un disco que se retiró.
          --usage              Muestra el consumo de esta versión de Atalaya.
          --set-bmc-credential     Guarda cifrados el usuario y la contraseña del BMC.
          --forget-bmc-credential  Borra la credencial del BMC.
          --show-bmc-certificate <https://IP>   Muestra la huella del certificado del BMC, sin enviar credenciales.
          --set-bmc <https://IP> <huella>       Configura el BMC que se lee por Redfish.
          --forget-bmc                          Deja de leer el BMC.
        """);
    return 2;
}
