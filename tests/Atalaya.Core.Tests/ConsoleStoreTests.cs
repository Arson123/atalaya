using Atalaya.Console;
using Atalaya.Core;

namespace Atalaya.Tests;

public sealed class ConsoleStoreTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");
    private readonly ConsoleStore _store;

    public ConsoleStoreTests()
    {
        Directory.CreateDirectory(_directory);
        _store = new ConsoleStore(Path.Combine(_directory, "console.db"));
    }

    public void Dispose()
    {
        _store.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void AddedAgent_AuthenticatesWithItsToken_AndOnlyTheHashIsStored()
    {
        var token = _store.AddAgent("servidor-1", "compra-2026-03", Now);

        Assert.True(ConsoleToken.IsValid(token));
        Assert.Equal("servidor-1", _store.Authenticate(token));
        Assert.Null(_store.Authenticate(ConsoleToken.Generate()));
        Assert.Null(_store.Authenticate("no es un token"));

        _store.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Assert.DoesNotContain(token, File.ReadAllText(Path.Combine(_directory, "console.db"), System.Text.Encoding.Latin1));
    }

    [Fact]
    public void RevokedAgent_IsRejected_AndCanBeEnrolledAgainWithANewToken()
    {
        var old = _store.AddAgent("servidor-1", "lote-a", Now);
        Assert.Throws<InvalidOperationException>(() => _store.AddAgent("servidor-1", "lote-a", Now));

        Assert.True(_store.Revoke("servidor-1"));
        Assert.Null(_store.Authenticate(old));
        Assert.False(_store.Revoke("no-existe"));

        var renewed = _store.AddAgent("servidor-1", "lote-b", Now);
        Assert.Equal("servidor-1", _store.Authenticate(renewed));
        Assert.Null(_store.Authenticate(old));
        Assert.Equal("lote-b", Assert.Single(_store.Agents()).Lote);
    }

    [Theory]
    [InlineData("", "lote")]
    [InlineData("nombre", "")]
    [InlineData("con\nsalto", "lote")]
    [InlineData("nombre", "con\tcontrol")]
    public void InvalidNamesOrLots_AreRejected(string name, string lote) =>
        Assert.Throws<ArgumentException>(() => _store.AddAgent(name, lote, Now));

    [Fact]
    public void Save_KeepsTheLastSnapshot_AndItsTime()
    {
        _store.AddAgent("servidor-1", "lote-a", Now);
        _store.AddAgent("servidor-2", "lote-a", Now);

        _store.Save("servidor-1", """{ "status": "Warning" }""", Now.AddMinutes(1));
        _store.Save("servidor-1", """{ "status": "Ok" }""", Now.AddMinutes(2));

        var agents = _store.Agents().ToDictionary(a => a.Name);
        Assert.Equal((Now.AddMinutes(2), """{ "status": "Ok" }"""), (agents["servidor-1"].LastReceived, agents["servidor-1"].Snapshot));
        Assert.Null(agents["servidor-2"].LastReceived);
        Assert.Equal(Now.AddMinutes(2), _store.LastReceived("servidor-1"));
    }
}
