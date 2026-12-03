namespace Atalaya.Console;

/// <summary>Rutas que crea scripts/linux/install-console.sh.</summary>
internal static class ConsolePaths
{
    public const string ServiceUser = "atalaya-console";
    public const string Config = "/etc/atalaya-console/console.json";
    public const string Certificate = "/etc/atalaya-console/certificate.pem";
    public const string Key = "/etc/atalaya-console/key.pem";
    public const string Database = "/var/lib/atalaya-console/console.db";

    /// <param name="Listen">Dirección en la que escucha, por ejemplo 0.0.0.0.</param>
    /// <param name="Port">Mayor que 1023, para no necesitar permisos de root.</param>
    public sealed record Settings(string Listen = "0.0.0.0", int Port = 8443);
}

internal static class ConsoleCommands
{
    /// <summary>Opciones de --report en cualquier orden; null si no son válidas.</summary>
    public static (string By, string Format)? ParseReport(string[] options)
    {
        var by = "agents";
        var format = "text";
        for (var i = 0; i < options.Length; i += 2)
        {
            if (i + 1 >= options.Length)
                return null;
            switch (options[i])
            {
                case "--by" when options[i + 1] is "agents" or "model" or "firmware" or "lote":
                    by = options[i + 1];
                    break;
                case "--format" when options[i + 1] is "text" or "csv" or "json":
                    format = options[i + 1];
                    break;
                default:
                    return null;
            }
        }

        return (by, format);
    }
}
