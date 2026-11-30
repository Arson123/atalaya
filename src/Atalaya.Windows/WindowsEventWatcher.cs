using System.Diagnostics.Eventing.Reader;

namespace Atalaya.Windows;

/// <summary>
/// Avisa cuando llega un evento. Para no perder ninguno, primero hay que iniciar la suscripción y después leer el
/// registro; así también se procesan los eventos ocurridos con el servicio parado.
/// </summary>
public sealed class WindowsEventWatcher : IDisposable
{
    private readonly EventLogWatcher _watcher;

    private WindowsEventWatcher(EventLogWatcher watcher) => _watcher = watcher;

    /// <summary>Devuelve null si no se pudo iniciar la suscripción.</summary>
    /// <param name="onEvent">Se llama desde otro hilo cuando llega un evento.</param>
    /// <param name="onFailure">Se llama desde otro hilo si falla la suscripción.</param>
    public static WindowsEventWatcher? TryStart(
        string provider, int[] ids, Action onEvent, Action onFailure, string logName = "System")
    {
        var failed = false;
        var watcher = new EventLogWatcher(WindowsEventLog.CreateQuery(provider, ids, logName));
        watcher.EventRecordWritten += (_, e) =>
        {
            using var record = e.EventRecord;
            if (e.EventException is null && record is not null)
            {
                onEvent();
                return;
            }

            Volatile.Write(ref failed, true);
            onFailure();
        };

        try
        {
            watcher.Enabled = true;
            // Enabled no es fiable: sigue en true aunque el registro no exista. Por eso también se lee el registro.
            if (WindowsEventLog.Read(provider, ids, logName) is not null && !Volatile.Read(ref failed))
                return new WindowsEventWatcher(watcher);
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException)
        {
            // Se trata igual que una suscripción que no se pudo iniciar.
        }

        watcher.Dispose();
        return null;
    }

    public void Dispose() => _watcher.Dispose();
}
