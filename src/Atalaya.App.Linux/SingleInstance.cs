using System.Net.Sockets;

namespace Atalaya.App;

/// <summary>
/// Copia única de la app con un socket del usuario. Una copia nueva se conecta a la primera y, si no arranca en la
/// bandeja, le pide que muestre la ventana.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private const byte ShowRequest = (byte)'S';

    private readonly Socket _listener;
    private readonly string _path;
    private readonly CancellationTokenSource _stop = new();

    private SingleInstance(Socket listener, string path)
    {
        _listener = listener;
        _path = path;
    }

    /// <summary>Devuelve null si ya hay otra copia abierta; en ese caso, le avisa si hay que mostrar la ventana.</summary>
    public static SingleInstance? TryAcquire(string path, bool requestShow)
    {
        if (File.Exists(path))
        {
            try
            {
                using var other = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                other.Connect(new UnixDomainSocketEndPoint(path));
                if (requestShow)
                    other.Send([ShowRequest]);
                return null;
            }
            catch (SocketException)
            {
                // Nadie responde: es un resto de una copia que se cerró mal.
                File.Delete(path);
            }
        }

        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(4);
        return new(listener, path);
    }

    public void Listen(Action onShowRequest) => _ = Task.Run(async () =>
    {
        var buffer = new byte[1];
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var client = await _listener.AcceptAsync(_stop.Token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                if (await client.ReceiveAsync(buffer, timeout.Token) == 1 && buffer[0] == ShowRequest)
                    onShowRequest();
            }
            catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // Una conexión que falla no impide atender la siguiente.
            }
        }
    });

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Dispose();
        File.Delete(_path);
    }
}
