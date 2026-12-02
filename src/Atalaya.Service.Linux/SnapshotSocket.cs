using System.Globalization;
using System.Net.Sockets;
using System.Text;

namespace Atalaya.Service.Linux;

/// <summary>Socket Unix por el que el servicio solo envía el estado. Nunca lee nada del cliente.</summary>
public static class SnapshotSocket
{
    public const int MaxBytes = 4_000_000;

    private const int SolSocket = 1;

    // Valor de Linux en x86-64 y ARM64 (asm-generic/socket.h).
    private const int SoPeerCred = 17;

    private static readonly TimeSpan ClientTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Atiende clientes hasta que se cancele. Cualquier usuario local puede leer el estado.</summary>
    public static async Task ServeAsync(string path, Func<string> getSnapshot, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException();

        // La carpeta pertenece al servicio: un socket anterior es suyo y se reemplaza.
        File.Delete(path);
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        File.SetUnixFileMode(
            path,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite
                | UnixFileMode.OtherRead | UnixFileMode.OtherWrite);
        listener.Listen(16);
        while (true)
        {
            var client = await listener.AcceptAsync(cancellationToken);
            _ = SendAsync(client, getSnapshot());
        }
    }

    private static async Task SendAsync(Socket client, string snapshot)
    {
        using (client)
        {
            using var timeout = new CancellationTokenSource(ClientTimeout);
            try
            {
                await client.SendAsync(Encoding.UTF8.GetBytes(snapshot), timeout.Token);
                client.Shutdown(SocketShutdown.Both);
            }
            catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // Un cliente lento o que se va no afecta a los demás.
            }
        }
    }

    /// <summary>
    /// Devuelve el estado solo si el socket lo abrió la cuenta esperada, según el kernel. Null si falla, tarda demasiado
    /// o es demasiado grande.
    /// </summary>
    public static async Task<string?> ReadAsync(string path, uint expectedUid, TimeSpan timeout)
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        using var limit = new CancellationTokenSource(timeout);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), limit.Token);
            if (PeerUid(socket) != expectedUid)
                return null;

            var data = new MemoryStream();
            var buffer = new byte[65536];
            int read;
            while ((read = await socket.ReceiveAsync(buffer, limit.Token)) > 0)
            {
                if (data.Length + read > MaxBytes)
                    return null;
                data.Write(buffer, 0, read);
            }

            return Encoding.UTF8.GetString(data.ToArray());
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or IOException)
        {
            return null;
        }
    }

    /// <summary>Usuario del proceso que abrió el socket, según el kernel (struct ucred: pid, uid, gid).</summary>
    private static uint? PeerUid(Socket socket)
    {
        Span<byte> credentials = stackalloc byte[12];
        return socket.GetRawSocketOption(SolSocket, SoPeerCred, credentials) == credentials.Length
            ? BitConverter.ToUInt32(credentials[4..8])
            : null;
    }

    /// <summary>Devuelve el ID de un usuario según /etc/passwd, o null si no existe.</summary>
    public static uint? FindUid(string user, string passwdPath = "/etc/passwd")
    {
        try
        {
            return File.ReadLines(passwdPath)
                .Select(line => line.Split(':'))
                .Where(fields => fields.Length >= 3 && fields[0] == user)
                .Select(fields => uint.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var uid)
                    ? uid
                    : (uint?)null)
                .FirstOrDefault();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
