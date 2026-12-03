using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Atalaya.Core;

namespace Atalaya.Windows;

/// <summary>
/// La credencial del BMC se cifra con DPAPI de la máquina. Cualquier proceso que pueda leer el archivo puede
/// descifrarlo, así que solo pueden leerlo Administradores, SYSTEM y la cuenta del servicio del BMC.
/// </summary>
public static class WindowsBmcSecret
{
    public const string ServiceAccount = @"NT SERVICE\AtalayaBmc";

    private const int MaxBytes = 8192;

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Atalaya.Bmc.v1");

    /// <param name="readerAccount">Única cuenta, además de Administradores y SYSTEM, que puede leerlo.</param>
    public static void Save(string path, BmcCredential credential, string readerAccount)
    {
        var plain = credential.ToBytes();
        byte[] encrypted;
        try
        {
            encrypted = ProtectedData.Protect(plain, Entropy, DataProtectionScope.LocalMachine);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }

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

    /// <summary>Devuelve null si falta, no se puede leer o fue modificado.</summary>
    public static BmcCredential? Load(string path)
    {
        try
        {
            if (new FileInfo(path) is not { Exists: true, Length: > 0 and <= MaxBytes })
                return null;

            var plain = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.LocalMachine);
            try
            {
                return BmcCredential.Parse(plain);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return null;
        }
    }
}
