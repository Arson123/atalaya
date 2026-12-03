using Atalaya.Core;

namespace Atalaya.Linux;

/// <summary>
/// La credencial del BMC se cifra con <c>systemd-creds</c>, con el TPM2 si existe y la clave de la máquina, y solo
/// <c>atalaya-bmc.service</c> la recibe descifrada, en <c>$CREDENTIALS_DIRECTORY</c>.
/// </summary>
public static class LinuxBmcSecret
{
    public const string EncryptedPath = "/etc/atalaya/credentials/bmc.cred";

    private const int MaxBytes = 4096;

    /// <summary>Argumentos fijos: la credencial se pasa por la entrada estándar, nunca como argumento.</summary>
    public static IReadOnlyList<string> EncryptArguments { get; } = ["encrypt", "--name=bmc", "-", EncryptedPath];

    /// <summary>Devuelve null si no hay credencial o no es válida.</summary>
    public static BmcCredential? Load(string? credentialsDirectory)
    {
        if (string.IsNullOrEmpty(credentialsDirectory))
            return null;

        try
        {
            var path = Path.Combine(credentialsDirectory, "bmc");
            if (new FileInfo(path) is not { Exists: true, Length: > 0 and <= MaxBytes })
                return null;
            return BmcCredential.Parse(File.ReadAllBytes(path));
        }
        catch (Exception e) when (KernelFile.IsReadFailure(e))
        {
            return null;
        }
    }
}
