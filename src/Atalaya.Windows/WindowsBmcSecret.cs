using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Atalaya.Core;

namespace Atalaya.Windows;

/// <summary>
/// Secretos cifrados con DPAPI de la máquina. Cualquier proceso que pueda leer el archivo puede descifrarlo, así que
/// solo pueden leerlo Administradores, SYSTEM y la cuenta del servicio que lo usa.
/// </summary>
public static class WindowsSecret
{
    private const int MaxBytes = 8192;

    /// <param name="readerAccount">Única cuenta, además de Administradores y SYSTEM, que puede leerlo.</param>
    /// <param name="purpose">Separa los secretos: uno guardado para un fin no se descifra para otro.</param>
    public static void Save(string path, byte[] plain, string readerAccount, string purpose)
    {
        var encrypted = ProtectedData.Protect(plain, Entropy(purpose), DataProtectionScope.LocalMachine);

        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var account in new[]
                 {
                     (IdentityReference)new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                     new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                 })
        {
            security.AddAccessRule(new FileSystemAccessRule(account, FileSystemRights.FullControl, AccessControlType.Allow));
        }

        security.AddAccessRule(new FileSystemAccessRule(
            new NTAccount(readerAccount), FileSystemRights.Read, AccessControlType.Allow));

        // Se borra antes para que el archivo nuevo nazca con estos permisos y no herede los del anterior.
        File.Delete(path);
        using var stream = new FileInfo(path).Create(
            FileMode.CreateNew, FileSystemRights.Write | FileSystemRights.Read, FileShare.None, 4096, FileOptions.None,
            security);
        stream.Write(encrypted);
    }

    /// <summary>Devuelve null si falta, no se puede leer, fue modificado o se guardó para otro fin.</summary>
    public static byte[]? Load(string path, string purpose)
    {
        try
        {
            if (new FileInfo(path) is not { Exists: true, Length: > 0 and <= MaxBytes })
                return null;
            return ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy(purpose), DataProtectionScope.LocalMachine);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return null;
        }
    }

    private static byte[] Entropy(string purpose) => Encoding.UTF8.GetBytes($"Atalaya.{purpose}.v1");
}

/// <summary>La credencial del BMC: solo la leen Administradores, SYSTEM y el servicio AtalayaBmc.</summary>
public static class WindowsBmcSecret
{
    public const string ServiceAccount = @"NT SERVICE\AtalayaBmc";

    private const string Purpose = "Bmc";

    public static void Save(string path, BmcCredential credential, string readerAccount)
    {
        var plain = credential.ToBytes();
        try
        {
            WindowsSecret.Save(path, plain, readerAccount, Purpose);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>Devuelve null si falta, no se puede leer o fue modificado.</summary>
    public static BmcCredential? Load(string path)
    {
        if (WindowsSecret.Load(path, Purpose) is not { } plain)
            return null;
        try
        {
            return BmcCredential.Parse(plain);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }
}
