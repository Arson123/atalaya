using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Atalaya.Core.Redfish;

/// <param name="Json">Null si hubo un error.</param>
/// <param name="Error">Motivo legible, que nunca incluye la credencial.</param>
public sealed record RedfishResponse(JsonDocument? Json, string? Error);

/// <summary>
/// Solo hace peticiones GET a rutas de Redfish del BMC configurado, por HTTPS, con la huella del certificado fija,
/// sin redirecciones y con límites de tiempo y tamaño.
/// </summary>
public sealed class RedfishClient : IDisposable
{
    public const int MaxBytes = 1_048_576;

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    private readonly HttpClient _http;
    private readonly Uri _baseUri;
    private readonly TimeSpan _timeout;
    private volatile bool _pinMismatch;

    /// <param name="handler">Solo para pruebas; en uso real se crea uno con la huella fija.</param>
    /// <param name="timeout">Solo para pruebas.</param>
    public RedfishClient(
        BmcSettings settings, BmcCredential credential, HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    {
        _baseUri = new Uri(settings.Url);
        _timeout = timeout ?? DefaultTimeout;
        var fingerprint = settings.NormalizedFingerprint;
        _http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ConnectTimeout = _timeout,
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                {
                    var matches = CertificatePin.Matches(certificate, fingerprint);
                    _pinMismatch |= !matches;
                    return matches;
                },
            },
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credential.User}:{credential.Password}")));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public void Dispose() => _http.Dispose();

    public async Task<RedfishResponse> GetAsync(string path, CancellationToken cancellationToken)
    {
        if (!IsRedfishPath(path))
            return Failure("ruta no permitida");

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_timeout);
        try
        {
            using var response = await _http.GetAsync(
                new Uri(_baseUri, path), HttpCompletionOption.ResponseHeadersRead, limit.Token);
            var code = (int)response.StatusCode;
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return Failure($"credenciales rechazadas ({code})");
            if (code is >= 300 and < 400)
                return Failure("redirección no permitida");
            if (!response.IsSuccessStatusCode)
                return Failure($"el BMC respondió {code}");
            if (response.Content.Headers.ContentLength > MaxBytes)
                return Failure("respuesta demasiado grande");

            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
            var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, limit.Token)) > 0)
            {
                if (buffer.Length + read > MaxBytes)
                    return Failure("respuesta demasiado grande");
                buffer.Write(chunk, 0, read);
            }

            try
            {
                return new RedfishResponse(JsonDocument.Parse(buffer.ToArray()), null);
            }
            catch (JsonException)
            {
                return Failure("respuesta no válida");
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failure("sin respuesta del BMC");
        }
        catch (HttpRequestException)
        {
            return Failure(_pinMismatch ? "huella distinta del certificado del BMC" : "sin respuesta del BMC");
        }
    }

    /// <summary>
    /// Conecta sin enviar credenciales y devuelve la huella del certificado, para que el administrador la compruebe.
    /// Devuelve null si no se pudo conectar.
    /// </summary>
    public static async Task<string?> CertificateFingerprintAsync(Uri url, CancellationToken cancellationToken)
    {
        byte[]? hash = null;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(DefaultTimeout);
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(url.Host.Trim('[', ']'), url.Port, limit.Token);
            await using var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false, (_, certificate, _, _) =>
            {
                if (certificate is not null)
                    hash = SHA256.HashData(certificate.GetRawCertData());
                // Solo se lee el certificado: la conexión no se usa para nada más.
                return false;
            });
            await ssl.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions { TargetHost = url.Host.Trim('[', ']') }, limit.Token);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException
                                      or System.Security.Authentication.AuthenticationException)
        {
            // Rechazar el certificado a propósito también termina aquí.
        }

        return hash is null ? null : CertificatePin.Format(hash);
    }

    private static bool IsRedfishPath(string path) =>
        (path == "/redfish/v1" || path.StartsWith("/redfish/v1/", StringComparison.Ordinal) || path.StartsWith("/redfish/v1?", StringComparison.Ordinal))
        && !path.Contains("..", StringComparison.Ordinal)
        && !path.Contains('#')
        && !path.Contains('\\')
        && !path.Contains("//", StringComparison.Ordinal);

    private static RedfishResponse Failure(string error) => new(null, error);
}
