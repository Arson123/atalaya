using Atalaya.Core.Redfish;
using Atalaya.Core;
using Atalaya.Windows;
using Microsoft.Data.Sqlite;

namespace Atalaya.Collector;

/// <summary>
/// Acepta cambios de hardware hechos a propósito. No modifica el hardware. Los permisos de la carpeta de datos
/// impiden usarlo sin ser administrador.
/// </summary>
internal static class AdminCommands
{
    public static int AcceptMemory() => WithHistory(history =>
    {
        if (WindowsMemory.Read(baseline: null).Modules is not { Count: > 0 } modules)
            return Fail("No se pudo leer la RAM. La referencia no ha cambiado.");

        history.SaveMemoryBaseline(modules);
        Console.WriteLine($"Nueva referencia: {modules.Count} módulos, {modules.Sum(m => m.Gigabytes):G29} GB.");
        return 0;
    });

    public static int ShowMissingDisks() => WithHistory(history =>
    {
        if (WindowsDisk.Read() is not { } current)
            return Fail("No se pudieron leer los discos.");

        var missing = history.ReadKnownDisks().Where(known => current.All(d => d.Id != known.Id)).ToList();
        foreach (var disk in missing)
            Console.WriteLine($"{disk.Model} | ID: {disk.Id}");
        if (missing.Count == 0)
            Console.WriteLine("No falta ningún disco conocido.");
        return 0;
    });

    public static int ForgetDisk(string id) => WithHistory(history =>
    {
        if (!history.ForgetDisk(id))
            return Fail("No hay ningún disco conocido con ese ID. Usa --missing-disks para ver los que faltan.");

        Console.WriteLine("Atalaya ya no esperará ese disco. Si lo vuelves a conectar, lo detectará de nuevo.");
        return 0;
    });

    public static int ShowUsage() => WithHistory(history =>
    {
        if (UsageSummary.Create(history.ReadUsage(AtalayaInfo.Version)) is not { } usage)
            return Fail($"La medición de la versión {AtalayaInfo.Version} aún no está disponible para los dos servicios.");

        Console.WriteLine($"Versión {AtalayaInfo.Version}. Incluye los lectores y smartctl, pero no los procesos de WMI.");
        foreach (var service in usage.Services)
        {
            Console.WriteLine(
                $"{service.Service}: {service.Hours:0.0000} h, {service.CpuPercent:0.0000} % de CPU, "
                + $"{service.PeakMegabytes:0.00} MB como máximo");
        }

        Console.WriteLine($"Horas válidas: {usage.Hours:0.0000} de {UsageSummary.RequiredHours}");
        Console.WriteLine($"CPU media total: {usage.CpuPercent:0.0000} % (límite: menos de {UsageSummary.MaxCpuPercent} %)");
        Console.WriteLine($"Memoria privada máxima: {usage.PeakMegabytes:0.00} MB (límite: {UsageSummary.MaxMegabytes} MB)");
        Console.WriteLine(usage.IsAccepted
            ? "Resultado: cumple los tres límites."
            : usage.Hours < UsageSummary.RequiredHours
                ? "Resultado: la medición aún no ha terminado."
                : "Resultado: NO cumple los límites.");
        return 0;
    });

    private static int WithHistory(Func<HistoryStore, int> action)
    {
        // Sin permisos, File.Exists también devuelve false.
        if (!File.Exists(AtalayaPaths.History))
            return Fail("No se encontró el historial. Comprueba la instalación y ejecuta el comando como administrador.");

        try
        {
            using var history = new HistoryStore(AtalayaPaths.History);
            return action(history);
        }
        catch (SqliteException e)
        {
            return Fail($"No se pudo usar el historial. Ejecuta el comando como administrador. Detalle: {e.Message}");
        }
    }

    public static int SetBmcCredential()
    {
        if (!IsAdministrator())
            return Fail("Este comando necesita permisos de administrador.");

        var (credential, problem) = BmcCredentialPrompt.ReadFromConsole();
        if (credential is null)
            return Fail($"No se guardó la credencial: {problem}.");

        try
        {
            WindowsBmcSecret.Save(AtalayaPaths.BmcSecret, credential, WindowsBmcSecret.ServiceAccount);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
                                      or System.Security.Principal.IdentityNotMappedException)
        {
            // El mensaje de estas excepciones no incluye la credencial.
            return Fail($"No se guardó la credencial. Comprueba que Atalaya está instalado. Detalle: {e.Message}");
        }

        Console.WriteLine("Credencial del BMC guardada y cifrada. El servicio del BMC la usará en su próxima lectura.");
        return 0;
    }

    public static int ForgetBmcCredential()
    {
        if (!IsAdministrator())
            return Fail("Este comando necesita permisos de administrador.");

        File.Delete(AtalayaPaths.BmcSecret);
        Console.WriteLine("Credencial del BMC borrada.");
        return 0;
    }

    public static int SetBmc(string? url, string? fingerprint)
    {
        if (!IsAdministrator())
            return Fail("Este comando necesita permisos de administrador.");

        var settings = url is null ? null : new BmcSettings(url, fingerprint!);
        if (BmcConfigFile.Update(AtalayaPaths.Config, settings, null) is { } problem)
            return Fail($"No se cambió la configuración: {problem}");

        // El servicio principal solo lee la configuración al arrancar; el del BMC la vuelve a leer en cada ciclo.
        RestartIfRunning("AtalayaCollector");
        Console.WriteLine(settings is null
            ? "Atalaya deja de leer el BMC."
            : "BMC configurado. Guarda su credencial con --set-bmc-credential si aún no lo has hecho.");
        return 0;
    }

    public static int ShowBmcCertificate(string url) => BmcCertificate.Show(url);

    public const string ConsolePurpose = "Console";

    /// <summary>Configura la consola central; con null deja de enviar. El servicio de envío la relee en cada ciclo.</summary>
    public static int SetConsole(string? url, string? fingerprint)
    {
        if (!IsAdministrator())
            return Fail("Este comando necesita permisos de administrador.");

        var settings = url is null ? null : new ConsoleSettings(url, fingerprint!);
        if (BmcConfigFile.UpdateConsole(AtalayaPaths.Config, settings, null) is { } problem)
            return Fail($"No se cambió la configuración: {problem}");
        if (settings is null)
            File.Delete(AtalayaPaths.ConsoleSecret);

        Console.WriteLine(settings is null
            ? "Atalaya deja de enviar su estado a la consola central."
            : "Consola configurada. Guarda el token de este equipo con --set-console-token si aún no lo has hecho.");
        return 0;
    }

    public static int SetConsoleToken()
    {
        if (!IsAdministrator())
            return Fail("Este comando necesita permisos de administrador.");

        var token = BmcCredentialPrompt.ReadHiddenLine("Token de la consola (no se muestra): ")?.Trim();
        if (token is null || !ConsoleToken.IsValid(token))
            return Fail("No se guardó el token: no tiene el formato que da la consola (--add-agent).");

        try
        {
            WindowsSecret.Save(
                AtalayaPaths.ConsoleSecret, System.Text.Encoding.UTF8.GetBytes(token), SnapshotPipe.UplinkAccount, ConsolePurpose);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
                                      or System.Security.Principal.IdentityNotMappedException)
        {
            return Fail($"No se guardó el token. Comprueba que Atalaya está instalado. Detalle: {e.Message}");
        }

        // La cuenta del servicio de envío debe poder leer el canal local, que se crea al arrancar el servicio principal.
        RestartIfRunning("AtalayaCollector");
        Console.WriteLine("Token guardado y cifrado. El servicio de envío lo usará en su próximo ciclo.");
        return 0;
    }

    public static async Task<int> RunTestAsync(string[] arguments)
    {
        if (!IsAdministrator())
            return Fail("Este comando necesita permisos de administrador.");

        var settings = AtalayaConfig.Parse(File.ReadAllText(AtalayaPaths.Config)).ActiveTests;
        return await Atalaya.Core.Active.ActiveTestCommand.RunAsync(
            arguments, ActiveTests, settings, System.Security.Principal.WindowsIdentity.GetCurrent().Name,
            AtalayaPaths.ActiveTestLog, AtalayaPaths.ActiveTestLock);
    }

    /// <summary>Lo lanza cada hora la tarea \Atalaya\PruebasActivas, como SYSTEM.</summary>
    public static async Task<int> RunScheduledTestsAsync()
    {
        if (!IsAdministrator())
            return Fail("Este comando necesita permisos de administrador.");

        var settings = AtalayaConfig.Parse(File.ReadAllText(AtalayaPaths.Config)).ActiveTests;
        return await Atalaya.Core.Active.ActiveTestCommand.RunScheduledAsync(
            ActiveTests, settings, WindowsBattery.IsOnAcPower(), AtalayaPaths.ActiveTestLog, AtalayaPaths.ActiveTestLock);
    }

    public static async Task<int> CancelTestAsync(string[] arguments)
    {
        if (!IsAdministrator())
            return Fail("Este comando necesita permisos de administrador.");

        return await Atalaya.Core.Active.ActiveTestCommand.CancelAsync(
            arguments, ActiveTests, System.Security.Principal.WindowsIdentity.GetCurrent().Name, AtalayaPaths.ActiveTestLog);
    }

    /// <summary>Abre el Diagnóstico de memoria de Windows, que pregunta si reiniciar ahora o en el próximo arranque.</summary>
    public static async Task<int> OfflineDiagnosticAsync(string[] arguments)
    {
        if (!IsAdministrator())
            return Fail("Este comando necesita permisos de administrador.");

        var memory = Atalaya.Core.Active.OfflineDiagnostic.Memory(TimeSpan.FromHours(1), _ =>
        {
            using var process = System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "mdsched.exe"))
                {
                    UseShellExecute = false,
                });
            return Task.FromResult(
                "se abrió el Diagnóstico de memoria de Windows: elige reiniciar ahora o en el próximo arranque. "
                + "Atalaya leerá el resultado al volver");
        });
        var settings = AtalayaConfig.Parse(File.ReadAllText(AtalayaPaths.Config)).ActiveTests;
        return await Atalaya.Core.Active.ActiveTestCommand.OfflineDiagnosticAsync(
            arguments, memory, settings, ReadSnapshotAsync, System.Security.Principal.WindowsIdentity.GetCurrent().Name,
            AtalayaPaths.ActiveTestLog, AtalayaPaths.ActiveTestLock);
    }

    // El mismo canal de solo lectura que usa la app.
    private static async Task<MachineSnapshot?> ReadSnapshotAsync() =>
        SnapshotPipe.FindServiceSid() is { } owner
        && await SnapshotPipe.ReadAsync(SnapshotPipe.DefaultName, owner, TimeSpan.FromSeconds(5)) is { } json
            ? MachineSnapshot.Parse(json)
            : null;

    private static IReadOnlyList<Atalaya.Core.Active.ActiveTestDefinition> ActiveTests =>
        Atalaya.Core.Active.ActiveTestCatalog.Create(AtalayaPaths.Smartctl);

    private static void RestartIfRunning(string name)
    {
        try
        {
            using var service = new System.ServiceProcess.ServiceController(name);
            if (service.Status != System.ServiceProcess.ServiceControllerStatus.Running)
                return;

            service.Stop();
            service.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
            service.Start();
        }
        catch (Exception e) when (e is InvalidOperationException or System.ServiceProcess.TimeoutException)
        {
            Console.Error.WriteLine($"No se pudo reiniciar {name}; reinícialo para aplicar el cambio. Detalle: {e.Message}");
        }
    }

    private static bool IsAdministrator() =>
        new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
