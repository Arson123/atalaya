using System.Net;
using System.Text.Json.Serialization;

namespace Atalaya.Core;

/// <summary>BMC del servidor que se consulta por Redfish. La contraseña nunca está aquí (RF-SRV-05).</summary>
/// <param name="Url">Solo https y una dirección IP, para que la red del servicio se pueda limitar a ella.</param>
/// <param name="CertificateSha256">Huella SHA-256 del certificado del BMC; se admiten «:» y minúsculas.</param>
public sealed record BmcSettings(string Url, string CertificateSha256, int IntervalSeconds = 300)
{
    [JsonIgnore]
    public string Host => PinnedEndpoint.Host(Url);

    [JsonIgnore]
    public string NormalizedFingerprint => PinnedEndpoint.Normalize(CertificateSha256);

    internal string? FindProblem() => PinnedEndpoint.Problem("bmc", Url, CertificateSha256, IntervalSeconds);
}

/// <summary>Consola central (HU-036). El token nunca está aquí.</summary>
public sealed record ConsoleSettings(string Url, string CertificateSha256, int IntervalSeconds = 60)
{
    [JsonIgnore]
    public string Host => PinnedEndpoint.Host(Url);

    [JsonIgnore]
    public string NormalizedFingerprint => PinnedEndpoint.Normalize(CertificateSha256);

    internal string? FindProblem() => PinnedEndpoint.Problem("console", Url, CertificateSha256, IntervalSeconds);
}

/// <summary>Destino HTTPS con una dirección IP y la huella de su certificado fija.</summary>
internal static class PinnedEndpoint
{
    public static string Host(string url) => new Uri(url).Host.Trim('[', ']');

    public static string Normalize(string fingerprint) =>
        fingerprint.Replace(":", "", StringComparison.Ordinal).ToUpperInvariant();

    public static string? Problem(string field, string url, string fingerprint, int intervalSeconds)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || uri.UserInfo.Length > 0
            || uri.AbsolutePath != "/"
            || uri.Query.Length > 0
            || uri.Fragment.Length > 0
            || !IPAddress.TryParse(uri.Host.Trim('[', ']'), out _))
        {
            return $"{field}.url debe ser https y una dirección IP, sin usuario ni ruta.";
        }

        var normalized = Normalize(fingerprint);
        if (normalized.Length != 64 || !normalized.All(char.IsAsciiHexDigit))
            return $"{field}.certificateSha256 debe tener 64 caracteres hexadecimales.";
        return intervalSeconds is < 60 or > 3600 ? $"{field}.intervalSeconds debe estar entre 60 y 3600." : null;
    }
}
