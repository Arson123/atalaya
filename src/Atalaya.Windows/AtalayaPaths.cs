namespace Atalaya.Windows;

/// <summary>Rutas fijas. El instalador protege cada carpeta con sus propios permisos.</summary>
public static class AtalayaPaths
{
    private static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Atalaya");

    /// <summary>Solo la pueden modificar los administradores.</summary>
    public static string Config { get; } = Path.Combine(Root, "config", "atalaya.json");

    /// <summary>Solo el lector SMART escribe aquí; el servicio principal solo lee.</summary>
    public static string SmartReport { get; } = Path.Combine(Root, "smart", "smart.json");

    /// <summary>Solo el servicio principal escribe aquí; lo leen windows_exporter (SYSTEM) y los administradores.</summary>
    public static string Metrics { get; } = Path.Combine(Root, "metrics", "atalaya.prom");

    /// <summary>Solo el servicio del BMC escribe aquí; el servicio principal solo lee.</summary>
    public static string BmcReport { get; } = Path.Combine(Root, "bmc", "bmc.json");

    /// <summary>Solo la pueden leer los administradores y el servicio del BMC.</summary>
    public static string BmcSecret { get; } = Path.Combine(Root, "secrets", "bmc.bin");

    /// <summary>Token de la consola central: solo lo pueden leer los administradores y el servicio AtalayaUplink.</summary>
    public static string ConsoleSecret { get; } = Path.Combine(Root, "secrets", "console.bin");

    public static string History { get; } = Path.Combine(Root, "data", "history.db");

    public static string Logs { get; } = Path.Combine(Root, "data", "logs");

    /// <summary>Registro de las pruebas activas (RF-ACT-08): solo administradores y el servicio.</summary>
    public static string ActiveTestLog { get; } = Path.Combine(Root, "data", "active-tests.jsonl");

    public static string ActiveTestLock { get; } = Path.Combine(Root, "data", "active-test.lock");

    public static string Smartctl { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "smartmontools", "bin", "smartctl.exe");
}
