using System.Net;
using System.Text.Json.Serialization;

namespace Atalaya.Core;

/// <summary>BMC del servidor que se consulta por Redfish. La contraseña nunca está aquí (RF-SRV-05).</summary>
/// <param name="Url">Solo https y una dirección IP, para que la red del servicio se pueda limitar a ella.</param>
/// <param name="CertificateSha256">Huella SHA-256 del certificado del BMC; se admiten «:» y minúsculas.</param>
public sealed record BmcSettings(string Url, string CertificateSha256, int IntervalSeconds = 300)
{
    [JsonIgnore]
    public string Host => new Uri(Url).Host.Trim('[', ']');

    [JsonIgnore]
    public string NormalizedFingerprint => CertificateSha256.Replace(":", "", StringComparison.Ordinal).ToUpperInvariant();

    internal string? FindProblem()
    {
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || uri.UserInfo.Length > 0
            || uri.AbsolutePath != "/"
            || uri.Query.Length > 0
            || uri.Fragment.Length > 0
            || !IPAddress.TryParse(uri.Host.Trim('[', ']'), out _))
        {
            return "bmc.url debe ser https y una dirección IP, sin usuario ni ruta.";
        }

        if (NormalizedFingerprint.Length != 64 || !NormalizedFingerprint.All(char.IsAsciiHexDigit))
            return "bmc.certificateSha256 debe tener 64 caracteres hexadecimales.";
        return IntervalSeconds is < 60 or > 3600 ? "bmc.intervalSeconds debe estar entre 60 y 3600." : null;
    }
}
