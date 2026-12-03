using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Atalaya.Console;
using Atalaya.Core;
using Atalaya.Core.Central;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Atalaya.Tests;

/// <summary>Arranca la consola de verdad, solo en 127.0.0.1 y con un certificado temporal.</summary>
public sealed class ConsoleServerTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");
    private readonly X509Certificate2 _certificate;
    private ConsoleStore _store = null!;
    private WebApplication _app = null!;
    private DateTimeOffset _now = Start;
    private string _url = "";

    public ConsoleServerTests()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=consola-prueba", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var temporary = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        // Kestrel en Windows necesita la clave en un formato exportable.
        _certificate = X509CertificateLoader.LoadPkcs12(temporary.Export(X509ContentType.Pkcs12), null);
    }

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_directory);
        _store = new ConsoleStore(Path.Combine(_directory, "console.db"));
        _app = ConsoleServer.Build(_store, _certificate, IPAddress.Loopback, 0, () => _now);
        await _app.StartAsync();
        var addresses = _app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()
            .Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!.Addresses;
        _url = addresses.Single();
    }

    public async Task DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        _store.Dispose();
        _certificate.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    private ConsoleSettings Settings(string? fingerprint = null) =>
        new(_url + "/", fingerprint ?? Convert.ToHexString(SHA256.HashData(_certificate.RawData)));

    private static string Snapshot(DateTimeOffset time) => MachineSnapshot.Create(
        [Reading.Reported(new("disk", "MODELO:S1", "MODELO", "smartctl", time, "0.3.0", "FW1"), "ata.5.raw", HealthStatus.Ok, 0, null, "prueba")],
        isVirtualMachine: false, time, "0.3.0").ToJson();

    private async Task<string?> Send(string token, string json, string? fingerprint = null)
    {
        using var client = new ConsoleClient(Settings(fingerprint), token);
        return await client.SendAsync(json, CancellationToken.None);
    }

    [Fact]
    public async Task ValidSnapshot_IsStored()
    {
        var token = _store.AddAgent("servidor-1", "lote-a", Start);

        Assert.Null(await Send(token, Snapshot(Start)));

        var agent = Assert.Single(_store.Agents());
        Assert.Equal(Start, agent.LastReceived);
        Assert.Contains("FW1", agent.Snapshot);
    }

    [Fact]
    public async Task UnknownOrRevokedToken_IsRejectedTheSameWay()
    {
        var token = _store.AddAgent("servidor-1", "lote-a", Start);
        var unknown = await Send(ConsoleToken.Generate(), Snapshot(Start));
        _store.Revoke("servidor-1");
        var revoked = await Send(token, Snapshot(Start));

        Assert.Contains("401", unknown);
        Assert.Equal(unknown, revoked);
        Assert.Null(Assert.Single(_store.Agents()).LastReceived);
    }

    [Fact]
    public async Task InvalidFutureOrHugeSnapshots_AreRejected()
    {
        var token = _store.AddAgent("servidor-1", "lote-a", Start);

        Assert.Contains("400", await Send(token, "{ roto"));
        Assert.Contains("400", await Send(token, Snapshot(Start.AddMinutes(5))));
        // La consola corta la conexión al pasar de 2 MB; según el momento, el equipo ve 413 o la conexión cerrada.
        Assert.Matches("413|sin respuesta", await Send(token, "\"" + new string('x', 2_100_000) + "\""));
        Assert.Null(Assert.Single(_store.Agents()).LastReceived);
    }

    [Fact]
    public async Task TooFrequentSends_AreRejected_ButNotForever()
    {
        var token = _store.AddAgent("servidor-1", "lote-a", Start);

        Assert.Null(await Send(token, Snapshot(Start)));
        _now = Start.AddSeconds(10);
        Assert.Contains("429", await Send(token, Snapshot(Start)));
        _now = Start.AddSeconds(31);
        Assert.Null(await Send(token, Snapshot(_now)));
    }

    [Fact]
    public async Task WrongFingerprint_SendsNothing()
    {
        var token = _store.AddAgent("servidor-1", "lote-a", Start);

        Assert.Contains("huella distinta", await Send(token, Snapshot(Start), new string('0', 64)));
        Assert.Null(Assert.Single(_store.Agents()).LastReceived);
    }

    [Fact]
    public async Task OnlyTheSnapshotAddressExists()
    {
        using var http = new HttpClient(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) => certificate?.RawData.SequenceEqual(_certificate.RawData) == true,
        });

        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(_url + "/")).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await http.GetAsync(_url + "/api/v1/snapshot")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsync(_url + "/api/v1/command", null)).StatusCode);
    }
}
