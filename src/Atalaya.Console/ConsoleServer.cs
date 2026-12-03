using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading.RateLimiting;
using Atalaya.Core;
using Atalaya.Core.Central;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Atalaya.Console;

/// <summary>
/// Servidor de la consola: una sola dirección para recibir el estado de los equipos (RNF-SEG-06). No hay ninguna
/// dirección para enviar órdenes (RNF-ARQ-04).
/// </summary>
internal static class ConsoleServer
{
    public const int MaxBodyBytes = 2_000_000;

    private static readonly TimeSpan MinimumInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(1);

    // Limita las peticiones de cada dirección, también las que no se pueden autenticar.
    private const int RequestsPerMinutePerAddress = 120;

    public static WebApplication Build(
        ConsoleStore store, X509Certificate2 certificate, IPAddress address, int port, Func<DateTimeOffset> now)
    {
        // Con una carpeta fija: si no, como servicio usaría «/» y vigilaría todo el disco al arrancar (minutos y 1 GB).
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = MaxBodyBytes;
            kestrel.Listen(address, port, listen =>
            {
                listen.Protocols = HttpProtocols.Http1AndHttp2;
                listen.UseHttps(certificate, https => https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13);
            });
        });
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
                RateLimitPartition.GetFixedWindowLimiter(
                    http.Connection.RemoteIpAddress?.ToString() ?? "desconocida",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = RequestsPerMinutePerAddress,
                        Window = TimeSpan.FromMinutes(1),
                    }));
        });

        var app = builder.Build();
        app.UseRateLimiter();
        // Una sola conexión a SQLite: las peticiones se atienden de una en una.
        var gate = new object();
        app.MapPost(ConsoleClient.SnapshotPath, async (HttpContext http) =>
        {
            var header = http.Request.Headers.Authorization.ToString();
            var token = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header["Bearer ".Length..] : "";
            string? agent;
            lock (gate)
                agent = store.Authenticate(token);
            // Desconocido o revocado: la misma respuesta, sin pistas.
            if (agent is null)
                return Results.StatusCode(StatusCodes.Status401Unauthorized);

            string json;
            try
            {
                using var reader = new StreamReader(http.Request.Body);
                json = await reader.ReadToEndAsync(http.RequestAborted);
            }
            catch (Microsoft.AspNetCore.Http.BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            var time = now();
            if (MachineSnapshot.Parse(json) is not { } snapshot || snapshot.Timestamp - time > ClockTolerance)
                return Results.StatusCode(StatusCodes.Status400BadRequest);

            lock (gate)
            {
                if (store.LastReceived(agent) is { } last && time - last < MinimumInterval && time >= last)
                    return Results.StatusCode(StatusCodes.Status429TooManyRequests);
                store.Save(agent, json, time);
            }

            return Results.NoContent();
        });
        return app;
    }
}
