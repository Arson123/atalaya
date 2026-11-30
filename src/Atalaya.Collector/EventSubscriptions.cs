using Atalaya.Windows;

namespace Atalaya.Collector;

/// <summary>Mantiene las suscripciones a los eventos de Windows y las reinicia si fallan.</summary>
internal sealed class EventSubscriptions(Action onEvent) : IDisposable
{
    private static readonly (string Provider, int[] Ids)[] Sources =
    [
        ("Microsoft-Windows-WHEA-Logger", [17, 18, 19, 47]),
        ("Microsoft-Windows-MemoryDiagnostics-Results", [1101, 1102, 1103, 1104, 1201, 1202]),
        ("Microsoft-Windows-WER-SystemErrorReporting", [1001]),
    ];

    private readonly List<WindowsEventWatcher> _watchers = [];
    private volatile bool _failed = true;

    /// <summary>Reinicia las suscripciones si hace falta. Devuelve true solo si funcionan todas.</summary>
    public bool EnsureStarted()
    {
        if (!_failed)
            return true;

        Dispose();
        // Se cambia antes de empezar para no ignorar un fallo que ocurra durante el inicio.
        _failed = false;
        foreach (var (provider, ids) in Sources)
        {
            if (WindowsEventWatcher.TryStart(provider, ids, onEvent, () => _failed = true) is { } watcher)
                _watchers.Add(watcher);
            else
                _failed = true;
        }

        return !_failed;
    }

    public void Dispose()
    {
        foreach (var watcher in _watchers)
            watcher.Dispose();
        _watchers.Clear();
    }
}
