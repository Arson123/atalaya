namespace Atalaya.Core.Redfish;

/// <summary>Comando --show-bmc-certificate, igual en Windows y Linux. No envía credenciales.</summary>
public static class BmcCertificate
{
    public static int Show(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            Console.Error.WriteLine("Indica la dirección del BMC con https, por ejemplo https://192.0.2.10");
            return 2;
        }

        var fingerprint = RedfishClient.CertificateFingerprintAsync(uri, CancellationToken.None).GetAwaiter().GetResult();
        if (fingerprint is null)
        {
            Console.Error.WriteLine("No se pudo conectar con el BMC ni leer su certificado.");
            return 1;
        }

        Console.WriteLine($"Huella SHA-256 del certificado: {fingerprint}");
        Console.WriteLine("Compruébala en la interfaz del BMC antes de guardarla con --set-bmc.");
        return 0;
    }
}
