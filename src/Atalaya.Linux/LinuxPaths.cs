namespace Atalaya.Linux;

/// <summary>Rutas que crea scripts/linux/install.sh. Solo root puede modificar el programa y la configuración.</summary>
public static class LinuxPaths
{
    public const string ServiceUser = "atalaya";
    public const string ReaderUser = "atalaya-reader";
    public const string Program = "/opt/atalaya/atalaya";
    public const string Config = "/etc/atalaya/atalaya.json";
    public const string History = "/var/lib/atalaya/history.db";
    public const string Logs = "/var/lib/atalaya/logs";
    public const string ActiveTestLog = "/var/lib/atalaya/active-tests.jsonl";
    public const string ActiveTestLock = "/var/lib/atalaya/active-test.lock";
    public const string SmartReport = "/var/lib/atalaya-reader/smart.json";
    public const string ReaderReport = "/var/lib/atalaya-reader/reader.json";
    public const string BmcUser = "atalaya-bmc";
    public const string BmcReport = "/var/lib/atalaya-bmc/bmc.json";
    public const string Socket = "/run/atalaya/snapshot.sock";
    // En memoria: no escribe en el disco en cada ciclo.
    public const string Metrics = "/run/atalaya/atalaya.prom";
    public const string Smartctl = "/usr/sbin/smartctl";
    // Del paquete datacenter-gpu-manager de NVIDIA.
    public const string Dcgmi = "/usr/bin/dcgmi";
}
