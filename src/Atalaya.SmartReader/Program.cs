using Atalaya.SmartReader;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

// Se ejecuta con permisos de administrador, así que no acepta órdenes.
if (args.Length > 0)
    return 2;

// Con una ruta fija, no se carga la configuración de la carpeta desde la que se abre el programa.
var builder = Host.CreateApplicationBuilder(
    new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
builder.Services.AddWindowsService(options => options.ServiceName = "AtalayaSmartReader");
builder.Services.AddHostedService<SmartReaderWorker>();
builder.Build().Run();
return 0;
