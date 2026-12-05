using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Atalaya.Windows;

namespace Atalaya.Tests;

public sealed class SnapshotPipeTests : IAsyncDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly SecurityIdentifier Me = WindowsIdentity.GetCurrent().User!;

    private readonly string _name = $"atalaya-test-{Guid.NewGuid():N}";
    private readonly CancellationTokenSource _stop = new();
    private Task _server = Task.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        try
        {
            await _server.WaitAsync(Timeout);
        }
        catch (OperationCanceledException)
        {
            // Es la forma normal de detener el servidor.
        }

        _stop.Dispose();
    }

    private void Start(Func<string> getSnapshot) => _server = SnapshotPipe.ServeAsync(_name, getSnapshot, _stop.Token);

    private Task<string?> Read(SecurityIdentifier? owner = null) => SnapshotPipe.ReadAsync(_name, owner ?? Me, Timeout);

    [Fact]
    public async Task Client_ReadsLatestSnapshotEachTime()
    {
        var count = 0;
        Start(() => $"estado ñ {Interlocked.Increment(ref count)}");

        for (var i = 1; i <= 10; i++)
            Assert.Equal($"estado ñ {i}", await Read());
    }

    [Fact]
    public async Task LargeSnapshot_IsComplete()
    {
        var text = new string('x', 500_000);
        Start(() => text);

        Assert.Equal(text, await Read());
    }

    [Fact]
    public async Task TooLargeSnapshot_IsRejected()
    {
        Start(() => new string('x', SnapshotPipe.MaxCharacters + 1));

        Assert.Null(await Read());
    }

    [Fact]
    public async Task CA08_ClientCannotOpenPipeForWriting()
    {
        Start(() => "datos");

        foreach (var direction in new[] { PipeDirection.Out, PipeDirection.InOut })
        {
            await using var client = new NamedPipeClientStream(".", _name, direction);
            Assert.Throws<UnauthorizedAccessException>(() => client.Connect(1000));
        }

        Assert.Equal("datos", await Read());
    }

    [Fact]
    public async Task CA08_PermissionsAllowOnlyLocalReading()
    {
        Start(() => "datos");
        await using var client = new NamedPipeClientStream(".", _name, PipeDirection.In);
        await client.ConnectAsync(1000);

        var security = client.GetAccessControl();
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();

        // Con Atalaya instalada existe AtalayaUplink, que solo puede leer.
        var uplink = SnapshotPipe.FindServiceSid(SnapshotPipe.UplinkAccount);
        Assert.Equal(uplink is null ? 3 : 4, rules.Count);
        if (uplink is not null)
        {
            var rule = Assert.Single(rules, r => r.IdentityReference.Equals(uplink));
            Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
            Assert.Equal((PipeAccessRights)0, rule.PipeAccessRights
                & (PipeAccessRights.WriteData | PipeAccessRights.CreateNewInstance
                    | PipeAccessRights.ChangePermissions | PipeAccessRights.TakeOwnership));
        }
        Assert.Contains(rules, r =>
            ((SecurityIdentifier)r.IdentityReference).IsWellKnown(WellKnownSidType.NetworkSid)
            && r.AccessControlType == AccessControlType.Deny);
        var interactive = Assert.Single(rules, r =>
            ((SecurityIdentifier)r.IdentityReference).IsWellKnown(WellKnownSidType.InteractiveSid));
        Assert.Equal(AccessControlType.Allow, interactive.AccessControlType);
        Assert.Equal((PipeAccessRights)0, interactive.PipeAccessRights
            & (PipeAccessRights.WriteData | PipeAccessRights.CreateNewInstance
                | PipeAccessRights.ChangePermissions | PipeAccessRights.TakeOwnership));
        Assert.Contains(rules, r => r.IdentityReference.Equals(Me));
        Assert.Equal(Me, security.GetOwner(typeof(SecurityIdentifier)));
    }

    [Fact]
    public async Task FakePipeOwner_IsRejected()
    {
        Start(() => "datos falsos");

        Assert.Null(await Read(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null)));
    }

    [Fact]
    public async Task OccupiedName_StopsTheServer()
    {
        Start(() => "datos");
        Assert.Equal("datos", await Read());

        var error = await Record.ExceptionAsync(
            () => SnapshotPipe.ServeAsync(_name, () => "otro", _stop.Token).WaitAsync(Timeout));

        Assert.True(error is UnauthorizedAccessException or IOException, $"Error inesperado: {error}");
    }

    [Fact]
    public async Task OccupiedName_IsRetriedWithoutStopping()
    {
        var failures = 0;
        using (new NamedPipeServerStream(_name, PipeDirection.Out, 1))
        {
            _server = SnapshotPipe.ServeWithRetryAsync(
                _name, () => "datos", _ => Interlocked.Increment(ref failures), TimeSpan.FromMilliseconds(50),
                _stop.Token);
            for (var i = 0; i < 100 && Volatile.Read(ref failures) < 2; i++)
                await Task.Delay(50);

            Assert.False(_server.IsCompleted, $"El canal se detuvo: {_server.Exception?.InnerException}");
            Assert.True(failures >= 2, $"Intentos fallidos: {failures}");
        }

        string? text = null;
        for (var i = 0; i < 20 && text is null; i++)
            text = await SnapshotPipe.ReadAsync(_name, Me, TimeSpan.FromSeconds(1));
        Assert.Equal("datos", text);
    }

    [Fact]
    public async Task CA01_WithoutServer_ReturnsNullWithinTimeout()
    {
        var watch = Stopwatch.StartNew();

        Assert.Null(await SnapshotPipe.ReadAsync(_name, Me, TimeSpan.FromMilliseconds(300)));
        Assert.True(watch.Elapsed < Timeout, $"Tardó {watch.Elapsed}");
    }

    [Fact]
    public async Task CA07_ClientsThatDoNotRead_DoNotBlockOthers()
    {
        Start(() => new string('x', 500_000));
        var stuck = new List<NamedPipeClientStream>();
        try
        {
            // Ocupan todas las conexiones sin leer nada.
            for (var i = 0; i < SnapshotPipe.Instances; i++)
            {
                var client = new NamedPipeClientStream(".", _name, PipeDirection.In);
                stuck.Add(client);
                await client.ConnectAsync(1000);
            }

            Assert.Equal(500_000, (await Read())?.Length);
        }
        finally
        {
            foreach (var client in stuck)
                await client.DisposeAsync();
        }
    }

    [Fact]
    public async Task ClientThatDisconnectsEarly_DoesNotStopTheServer()
    {
        Start(() => new string('x', 500_000));
        for (var i = 0; i < 20; i++)
        {
            await using var client = new NamedPipeClientStream(".", _name, PipeDirection.In);
            await client.ConnectAsync(5000);
        }

        Assert.Equal(500_000, (await Read())?.Length);
        Assert.False(_server.IsCompleted);
    }

    [Fact]
    public void UnknownServiceAccount_HasNoSid() =>
        Assert.Null(SnapshotPipe.FindServiceSid("Atalaya\\Cuenta-No-Existe"));
}
