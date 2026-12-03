using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Atalaya.Core;
using Atalaya.Core.Redfish;

namespace Atalaya.Tests;

public class RedfishClientTests
{
    private static readonly BmcSettings Settings = new(
        "https://192.0.2.10", "ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789");

    private static readonly BmcCredential Credential = new("admin", "pá:S3cr3t");

    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return send(request, ct);
        }
    }

    private static FakeHandler Respond(HttpStatusCode code, string body = "{}") =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) }));

    private static Task<RedfishResponse> Get(FakeHandler handler, string path = "/redfish/v1", TimeSpan? timeout = null)
    {
        var client = new RedfishClient(Settings, Credential, handler, timeout);
        return client.GetAsync(path, CancellationToken.None);
    }

    private static X509Certificate2 SelfSigned(string name)
    {
        using var key = ECDsa.Create();
        return new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
    }

    [Fact]
    public void Pin_MatchesOnlyTheSameCertificate()
    {
        using var bmc = SelfSigned("bmc");
        using var other = SelfSigned("bmc");
        var pin = Convert.ToHexString(SHA256.HashData(bmc.RawData));

        Assert.True(CertificatePin.Matches(bmc, pin));
        Assert.False(CertificatePin.Matches(other, pin));
        Assert.False(CertificatePin.Matches(null, pin));
        Assert.Equal(pin, CertificatePin.Format(SHA256.HashData(bmc.RawData)).Replace(":", ""));
    }

    [Fact]
    public async Task Ok_ReturnsJson_AndSendsBasicOnlyInTheHeader()
    {
        var handler = Respond(HttpStatusCode.OK, """{ "Id": "RootService" }""");

        var response = await Get(handler);

        Assert.Null(response.Error);
        Assert.Equal("RootService", response.Json!.RootElement.GetProperty("Id").GetString());
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://192.0.2.10/redfish/v1", request.RequestUri!.ToString());
        Assert.Equal("Basic", request.Headers.Authorization!.Scheme);
        Assert.Equal(
            "admin:pá:S3cr3t",
            Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization.Parameter!)));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "credenciales rechazadas")]
    [InlineData(HttpStatusCode.Forbidden, "credenciales rechazadas")]
    [InlineData(HttpStatusCode.Found, "redirección no permitida")]
    [InlineData(HttpStatusCode.InternalServerError, "500")]
    public async Task ErrorStatus_IsAnErrorWithoutThePassword(HttpStatusCode code, string expected)
    {
        var response = await Get(Respond(code));

        Assert.Null(response.Json);
        Assert.Contains(expected, response.Error);
        Assert.DoesNotContain("S3cr3t", response.Error);
    }

    [Fact]
    public async Task InvalidOrHugeBody_IsRejected()
    {
        Assert.Contains("no válida", (await Get(Respond(HttpStatusCode.OK, "{ roto"))).Error);
        var huge = "{ \"a\": \"" + new string('x', RedfishClient.MaxBytes) + "\" }";
        Assert.Contains("demasiado grande", (await Get(Respond(HttpStatusCode.OK, huge))).Error);
    }

    [Theory]
    [InlineData("/redfish")]
    [InlineData("/otra/cosa")]
    [InlineData("https://203.0.113.5/redfish/v1")]
    [InlineData("//203.0.113.5/redfish/v1")]
    [InlineData("/redfish/v1/../../etc")]
    [InlineData("/redfish/v1/Chassis#/Power")]
    public async Task PathOutsideRedfish_IsRejectedWithoutConnecting(string path)
    {
        var handler = Respond(HttpStatusCode.OK);

        var response = await Get(handler, path);

        Assert.Contains("ruta no permitida", response.Error);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Timeout_IsNoResponse()
    {
        var handler = new FakeHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        Assert.Contains("sin respuesta", (await Get(handler, timeout: TimeSpan.FromMilliseconds(50))).Error);
    }
}
