namespace Atalaya.Core;

/// <summary>
/// Espera entre lecturas que no se alarga con una suspensión (HU-021). Task.Delay no avanza con el equipo suspendido:
/// tras dormir 48 minutos, el informe SMART quedaba antiguo y los discos salían en Unknown hasta 30 minutos.
/// </summary>
public static class ReaderPause
{
    public static readonly TimeSpan Step = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Termina al llegar la hora real prevista o, si la hora retrocede, al pasar el intervalo según
    /// <paramref name="elapsed"/>, un reloj que no depende de la hora del sistema.
    /// </summary>
    public static async Task WaitAsync(
        TimeSpan interval,
        Func<DateTimeOffset> now,
        Func<TimeSpan> elapsed,
        Func<TimeSpan, CancellationToken, Task> delay,
        CancellationToken cancellationToken)
    {
        var due = now() + interval;
        var start = elapsed();
        while (true)
        {
            var byClock = due - now();
            var byElapsed = interval - (elapsed() - start);
            var remaining = byClock < byElapsed ? byClock : byElapsed;
            if (remaining <= TimeSpan.Zero)
                return;
            await delay(remaining < Step ? remaining : Step, cancellationToken);
        }
    }
}
