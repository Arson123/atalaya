using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Atalaya.Core.Redfish;

namespace Atalaya.Core.Central;

/// <summary>
/// Envía el estado a la consola central (HU-036) por HTTPS, con la huella del certificado fija y el token del equipo
/// solo en la cabecera. Si la huella no coincide, la conexión se corta antes de enviar el token.
/// </summary>
public sealed class ConsoleClient : IDisposable
{
    public const string SnapshotPath = "/api/v1/snapshot";

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    private readonly HttpClient _http;
    private readonly Uri _endpoint;
    private readonly TimeSpan _timeout;
    private bool _pinMismatch;

    /// <param name="handler">Solo para pruebas; en uso real se crea uno con la huella fija.</param>
    public ConsoleClient(ConsoleSettings settings, string token, HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    {
        _endpoint = new Uri(new Uri(settings.Url), SnapshotPath);
        _timeout = timeout ?? DefaultTimeout;
        _http = new HttpClient(
            handler ?? CertificatePin.CreateHandler(settings.NormalizedFingerprint, _timeout, () => _pinMismatch = true))
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    public void Dispose() => _http.Dispose();

    /// <returns>Null si la consola lo aceptó; si no, el motivo, que nunca incluye el token.</returns>
    public async Task<string?> SendAsync(string snapshotJson, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_timeout);
        try
        {
            using var content = new StringContent(snapshotJson, Encoding.UTF8, "application/json");
            using var response = await _http.PostAsync(_endpoint, content, limit.Token);
            var code = (int)response.StatusCode;
            return response.StatusCode switch
            {
                HttpStatusCode.NoContent or HttpStatusCode.OK => null,
                HttpStatusCode.Unauthorized => "token rechazado por la consola (401)",
                HttpStatusCode.TooManyRequests => "la consola rechazó demasiados envíos (429)",
                _ when code is >= 300 and < 400 => "redirección no permitida",
                _ => $"la consola respondió {code}",
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return "sin respuesta de la consola";
        }
        catch (HttpRequestException)
        {
            return _pinMismatch ? "huella distinta del certificado de la consola" : "sin respuesta de la consola";
        }
    }
}
