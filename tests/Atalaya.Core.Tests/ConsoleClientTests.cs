using System.Net;
using Atalaya.Core;
using Atalaya.Core.Central;

namespace Atalaya.Tests;

public class ConsoleClientTests
{
    private static readonly ConsoleSettings Settings = new("https://192.0.2.20:8443", new string('A', 64), 120);

    private static readonly string Token = ConsoleToken.Generate();

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Received { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Received.Add((request, await request.Content!.ReadAsStringAsync(ct)));
            return await send(request);
        }
    }

    private static Handler Respond(HttpStatusCode code) => new(_ => Task.FromResult(new HttpResponseMessage(code)));

    private static Task<string?> Send(Handler handler, string json = "{}")
    {
        using var client = new ConsoleClient(Settings, Token, handler);
        return client.SendAsync(json, CancellationToken.None);
    }

    [Fact]
    public async Task Accepted_SendsTheSnapshotWithTheTokenOnlyInTheHeader()
    {
        var handler = Respond(HttpStatusCode.NoContent);

        Assert.Null(await Send(handler, """{ "status": "Ok" }"""));

        var (request, body) = Assert.Single(handler.Received);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://192.0.2.20:8443/api/v1/snapshot", request.RequestUri!.ToString());
        Assert.Equal(("Bearer", Token), (request.Headers.Authorization!.Scheme, request.Headers.Authorization.Parameter));
        Assert.Equal("""{ "status": "Ok" }""", body);
        Assert.DoesNotContain(Token, request.RequestUri.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "token rechazado")]
    [InlineData(HttpStatusCode.TooManyRequests, "demasiados envíos")]
    [InlineData(HttpStatusCode.BadRequest, "400")]
    [InlineData(HttpStatusCode.Found, "redirección no permitida")]
    public async Task Rejected_IsAnErrorWithoutTheToken(HttpStatusCode code, string expected)
    {
        var error = await Send(Respond(code));

        Assert.Contains(expected, error);
        Assert.DoesNotContain(Token, error);
    }

    [Fact]
    public async Task Uplink_WithoutSettingsOrToken_DoesNotConnect()
    {
        UplinkService.CreateClient never = (_, _) => throw new InvalidOperationException("No debe conectarse.");
        Task<string?> Snapshot(CancellationToken _) => Task.FromResult<string?>("{}");

        Assert.Equal(TimeSpan.FromSeconds(60), await UplinkService.RunOnceAsync(null, Token, Snapshot, never, _ => { }, CancellationToken.None));
        Assert.Equal(TimeSpan.FromSeconds(120), await UplinkService.RunOnceAsync(Settings, null, Snapshot, never, _ => { }, CancellationToken.None));
    }

    [Fact]
    public async Task Uplink_ReportsFailuresAndKeepsGoing()
    {
        var log = new List<string>();
        var handler = new Handler(_ => throw new HttpRequestException("caída"));

        var delay = await UplinkService.RunOnceAsync(
            Settings, Token, _ => Task.FromResult<string?>("{}"), (s, t) => new ConsoleClient(s, t, handler), log.Add,
            CancellationToken.None);

        Assert.Equal(TimeSpan.FromSeconds(120), delay);
        Assert.Contains("sin respuesta de la consola", Assert.Single(log));

        log.Clear();
        await UplinkService.RunOnceAsync(
            Settings, Token, _ => Task.FromResult<string?>(null), (s, t) => new ConsoleClient(s, t, Respond(HttpStatusCode.NoContent)),
            log.Add, CancellationToken.None);
        Assert.Contains("no se pudo leer el estado", Assert.Single(log));
    }
}
