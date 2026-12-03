using Atalaya.Core;

namespace Atalaya.Linux;

/// <summary>
/// Secretos cifrados con <c>systemd-creds</c>, con el TPM2 si existe y la clave de la máquina. Solo el servicio que
/// los declara con <c>LoadCredentialEncrypted=</c> los recibe descifrados, en <c>$CREDENTIALS_DIRECTORY</c>.
/// </summary>
public static class LinuxSecret
{
    private const int MaxBytes = 4096;

    public static string EncryptedPath(string name) => $"/etc/atalaya/credentials/{name}.cred";

    /// <summary>Argumentos fijos: el secreto se pasa por la entrada estándar, nunca como argumento.</summary>
    public static IReadOnlyList<string> EncryptArguments(string name) =>
        ["encrypt", $"--name={name}", "-", EncryptedPath(name)];

    /// <summary>Devuelve null si no existe, está vacío o es demasiado grande.</summary>
    public static byte[]? Load(string? credentialsDirectory, string name)
    {
        if (string.IsNullOrEmpty(credentialsDirectory))
            return null;

        try
        {
            var path = Path.Combine(credentialsDirectory, name);
            return new FileInfo(path) is { Exists: true, Length: > 0 and <= MaxBytes } ? File.ReadAllBytes(path) : null;
        }
        catch (Exception e) when (KernelFile.IsReadFailure(e))
        {
            return null;
        }
    }
}

/// <summary>La credencial del BMC: solo <c>atalaya-bmc.service</c> la recibe descifrada.</summary>
public static class LinuxBmcSecret
{
    public static string EncryptedPath => LinuxSecret.EncryptedPath("bmc");

    public static IReadOnlyList<string> EncryptArguments { get; } = LinuxSecret.EncryptArguments("bmc");

    /// <summary>Devuelve null si no hay credencial o no es válida.</summary>
    public static BmcCredential? Load(string? credentialsDirectory) =>
        LinuxSecret.Load(credentialsDirectory, "bmc") is { } bytes ? BmcCredential.Parse(bytes) : null;
}
