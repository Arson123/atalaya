namespace Atalaya.Core;

// Códigos de Nagios; no indican la prioridad del rollup.
public enum HealthStatus
{
    Ok = 0,
    Warning = 1,
    Critical = 2,
    Unknown = 3,
}
