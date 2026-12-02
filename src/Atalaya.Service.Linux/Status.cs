using System.Globalization;
using Atalaya.Core;
using Atalaya.Linux;

namespace Atalaya.Service.Linux;

/// <summary>Muestra el estado en la terminal, sin permisos especiales, hasta que llegue la app de Linux.</summary>
internal static class Status
{
    // Con datos más antiguos, el estado se muestra como Unknown y nunca como el último OK.
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(3);

    public static async Task<int> ShowAsync()
    {
        var json = SnapshotSocket.FindUid(LinuxPaths.ServiceUser) is { } uid
            ? await SnapshotSocket.ReadAsync(LinuxPaths.Socket, uid, TimeSpan.FromSeconds(5))
            : null;
        if (json is null || MachineSnapshot.Parse(json) is not { } snapshot)
        {
            Console.WriteLine("Estado: Unknown. No se pudieron leer los datos del servicio de Atalaya.");
            return 1;
        }

        var now = DateTimeOffset.UtcNow;
        Console.WriteLine(
            $"Estado: {MachineSnapshot.StatusToShow(snapshot, now, MaxAge)}; cobertura: {snapshot.Read} de {snapshot.Expected}; "
            + $"versión {snapshot.CollectorVersion}; datos de hace {(now - snapshot.Timestamp).TotalSeconds:N0} s");
        foreach (var component in snapshot.Components)
        {
            Console.WriteLine($"[{component.Name}] {component.Status?.ToString() ?? "informativo"}; {component.Read} de {component.Expected}");
            foreach (var reading in component.Readings.Where(r => r.Status is not null and not HealthStatus.Ok))
            {
                var value = reading.Value is { } v ? $" = {v.ToString("G29", CultureInfo.InvariantCulture)} {reading.Unit}".TrimEnd() : "";
                Console.WriteLine($"  {reading.Status}: {reading.Explanation ?? reading.Metric + value}");
            }
        }

        foreach (var alert in snapshot.Alerts.Take(10))
            Console.WriteLine($"Aviso {alert.Time.ToLocalTime():dd/MM/yyyy HH:mm} {alert.Severity}: {alert.Explanation}");
        return 0;
    }

    /// <summary>systemd suma el consumo de cada servicio y de sus procesos.</summary>
    public static async Task<int> ShowUsageAsync()
    {
        var result = await ProcessRunner.RunAsync(
            "/usr/bin/systemctl",
            [
                "show", "atalaya.service", "atalaya-reader.service",
                "--property=Id,ActiveEnterTimestamp,CPUUsageNSec,MemoryPeak,NRestarts",
            ],
            TimeSpan.FromSeconds(10), 100_000);
        if (result is not { ExitCode: 0 })
        {
            Console.Error.WriteLine("No se pudo consultar systemd.");
            return 1;
        }

        Console.WriteLine($"Versión {AtalayaInfo.Version}. Consumo desde el último inicio de cada servicio:");
        Console.Write(result.Output);
        return 0;
    }
}
