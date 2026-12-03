using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Atalaya.Core.Redfish;

/// <summary>
/// Los BMC suelen tener un certificado propio que el sistema no reconoce. En lugar de la cadena de confianza, se exige
/// la huella SHA-256 que el administrador comprobó al configurarlo.
/// </summary>
public static class CertificatePin
{
    public static bool Matches(X509Certificate? certificate, string normalizedSha256) =>
        certificate is not null
        && string.Equals(
            Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData())), normalizedSha256,
            StringComparison.OrdinalIgnoreCase);

    /// <summary>Formato «AB:CD:…», como lo muestran los navegadores y OpenSSL.</summary>
    public static string Format(byte[] sha256) => string.Join(':', sha256.Select(b => b.ToString("X2")));

    /// <summary>
    /// Conexión HTTPS que solo acepta el certificado con la huella indicada, sin redirecciones, cookies ni proxy.
    /// </summary>
    /// <param name="onMismatch">Se llama si el certificado no coincide, para explicar el error.</param>
    public static SocketsHttpHandler CreateHandler(string normalizedSha256, TimeSpan connectTimeout, Action onMismatch) => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectTimeout = connectTimeout,
        SslOptions = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (_, certificate, _, _) =>
            {
                var matches = Matches(certificate, normalizedSha256);
                if (!matches)
                    onMismatch();
                return matches;
            },
        },
    };
}
