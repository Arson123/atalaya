using System.Globalization;
using Atalaya.Core;
using Atalaya.Linux;

namespace Atalaya.Service.Linux;

/// <summary>
/// Comandos de administración. Escriben con la cuenta del servicio, para no cambiar los permisos del historial. No
/// modifican el hardware.
/// </summary>
public static class AdminCommands
{
    public static int RegisterMemoryTest(string result, string date)
    {
        if (ParseMemoryTest(result, date, TimeZoneInfo.Local) is not var (outcome, time))
            return Fail("Usa: --memory-test passed|failed AAAA-MM-DD");

        return WithHistory(history =>
        {
            if (!ManualMemoryTest.Register(history, time, outcome, DateTimeOffset.Now))
                return Fail("La fecha no puede ser futura. No se ha registrado nada.");

            var text = outcome == MemoryTestOutcome.Passed ? "limpia" : "con errores";
            Console.WriteLine($"Registrada una prueba de memoria {text} del {date}. La app indicará que se registró a mano.");
            return 0;
        });
    }

    public static int AcceptMemory() => WithHistory(history =>
    {
        var report = ReaderReportFile.Read(LinuxPaths.ReaderReport, DateTimeOffset.UtcNow, TimeSpan.FromHours(1));
        if (report?.Smbios?.Modules is not { Count: > 0 } modules)
            return Fail("No se pudo leer la RAM. La referencia no ha cambiado.");

        history.SaveMemoryBaseline(modules);
        Console.WriteLine($"Nueva referencia: {modules.Count} módulos, {modules.Sum(m => m.Gigabytes):G29} GB.");
        return 0;
    });

    public static int ShowMissingDisks() => WithHistory(history =>
    {
        if (LinuxComponents.ReadDisks() is not { } current)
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

    /// <summary>Devuelve null si el resultado o la fecha no son válidos. La fecha es medianoche en la zona indicada.</summary>
    internal static (MemoryTestOutcome Outcome, DateTimeOffset Time)? ParseMemoryTest(
        string result, string date, TimeZoneInfo zone)
    {
        MemoryTestOutcome? outcome = result switch
        {
            "passed" => MemoryTestOutcome.Passed,
            "failed" => MemoryTestOutcome.Failed,
            _ => null,
        };
        if (outcome is null
            || !DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            return null;
        }

        var midnight = DateTime.SpecifyKind(day.Date, DateTimeKind.Unspecified);
        return (outcome.Value, new DateTimeOffset(midnight, zone.GetUtcOffset(midnight)));
    }

    private static int WithHistory(Func<HistoryStore, int> command)
    {
        using var history = new HistoryStore(LinuxPaths.History);
        return command(history);
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
