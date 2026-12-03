using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Atalaya.Core;

namespace Atalaya.Windows;

/// <summary>Canal local por el que el servicio solo envía datos. Nunca lee nada del cliente.</summary>
public static class SnapshotPipe
{
    public const string DefaultName = "Atalaya.Snapshot";
    public const string ServiceAccount = @"NT SERVICE\AtalayaCollector";

    public const string UplinkAccount = @"NT SERVICE\AtalayaUplink";
    public const int Instances = 4;
    public const int MaxCharacters = 4_000_000;

    private static readonly TimeSpan ClientTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Atiende clientes hasta que se cancele. Falla si otro programa ya usa el nombre del canal.</summary>
    public static async Task ServeAsync(string name, Func<string> getSnapshot, CancellationToken cancellationToken)
    {
        var servers = new List<NamedPipeServerStream>();
        try
        {
            // Las instancias se reutilizan sin cerrarlas, para que otro programa no pueda ocupar el nombre.
            for (var i = 0; i < Instances; i++)
                servers.Add(Create(name, isFirst: i == 0));

            // Si falla una instancia, se cierran todas para volver a crear el canal.
            await await Task.WhenAny(servers.Select(s => ServeClientsAsync(s, getSnapshot, cancellationToken)));
        }
        finally
        {
            foreach (var server in servers)
                await server.DisposeAsync();
        }
    }

    /// <summary>
    /// Si el canal falla, lo vuelve a intentar. Así, ocupar su nombre deja a la app sin datos, pero no detiene la
    /// vigilancia.
    /// </summary>
    public static async Task ServeWithRetryAsync(
        string name,
        Func<string> getSnapshot,
        Action<Exception> onFailure,
        TimeSpan retryDelay,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                await ServeAsync(name, getSnapshot, cancellationToken);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                onFailure(e);
            }

            await Task.Delay(retryDelay, cancellationToken);
        }
    }

    /// <summary>
    /// Lee los datos del servicio. Devuelve null si no responde, si envía demasiados datos o si el canal no
    /// pertenece a la cuenta esperada.
    /// </summary>
    public static async Task<string?> ReadAsync(
        string name,
        SecurityIdentifier expectedOwner,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);

        // Con Anonymous, un canal falso no puede usar la identidad del usuario.
        await using var client = new NamedPipeClientStream(
            ".", name, PipeDirection.In, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
        try
        {
            await client.ConnectAsync(limit.Token);
            if (!expectedOwner.Equals(client.GetAccessControl().GetOwner(typeof(SecurityIdentifier))))
                return null;

            using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
            return await BoundedText.ReadAsync(reader, MaxCharacters, limit.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Devuelve el SID de la cuenta, o null si no existe; por ejemplo, si el servicio no está instalado.</summary>
    public static SecurityIdentifier? FindServiceSid(string account = ServiceAccount)
    {
        try
        {
            return (SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier));
        }
        catch (Exception e) when (e is IdentityNotMappedException or SystemException)
        {
            return null;
        }
    }

    private static async Task ServeClientsAsync(
        NamedPipeServerStream server, Func<string> getSnapshot, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await server.WaitForConnectionAsync(cancellationToken);

                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                limit.CancelAfter(ClientTimeout);
                await server.WriteAsync(Encoding.UTF8.GetBytes(getSnapshot()), limit.Token);
                // Al desconectar se pierden los datos sin leer, así que se espera al cliente, pero con un límite.
                await Task.Run(server.WaitForPipeDrain, CancellationToken.None).WaitAsync(limit.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // El cliente no leyó a tiempo; se desconecta para atender a otro.
            }
            catch (IOException)
            {
                // El cliente se desconectó antes de terminar.
            }
            finally
            {
                Disconnect(server);
            }
        }
    }

    private static void Disconnect(NamedPipeServerStream server)
    {
        try
        {
            server.Disconnect();
        }
        catch (Exception e) when (e is InvalidOperationException or IOException)
        {
            // No había ningún cliente conectado.
        }
    }

    private static NamedPipeServerStream Create(string name, bool isFirst)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var account = identity.User ?? throw new InvalidOperationException("La cuenta del servicio no tiene SID.");

        var security = new PipeSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(account);
        Add(WellKnownSidType.NetworkSid, PipeAccessRights.FullControl, AccessControlType.Deny);
        Add(WellKnownSidType.InteractiveSid, PipeAccessRights.Read, AccessControlType.Allow);
        security.AddAccessRule(new(account, PipeAccessRights.FullControl, AccessControlType.Allow));
        // El servicio que envía el estado a la consola central no inicia sesión: se le permite leer, si existe.
        if (FindServiceSid(UplinkAccount) is { } uplink)
            security.AddAccessRule(new(uplink, PipeAccessRights.Read, AccessControlType.Allow));

        var options = PipeOptions.Asynchronous | (isFirst ? PipeOptions.FirstPipeInstance : PipeOptions.None);
        return NamedPipeServerStreamAcl.Create(
            name, PipeDirection.Out, Instances, PipeTransmissionMode.Byte, options, 0, 0, security);

        void Add(WellKnownSidType type, PipeAccessRights rights, AccessControlType access) =>
            security.AddAccessRule(new(new SecurityIdentifier(type, null), rights, access));
    }
}
