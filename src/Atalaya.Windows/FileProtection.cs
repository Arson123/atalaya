using System.Security.AccessControl;
using System.Security.Principal;

namespace Atalaya.Windows;

/// <summary>Comprueba que un usuario normal no pueda modificar ni reemplazar un programa.</summary>
public static class FileProtection
{
    private const int GenericAll = 0x10000000;
    private const int GenericWrite = 0x40000000;

    private const int WriteRights =
        (int)(FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteExtendedAttributes
            | FileSystemRights.WriteAttributes | FileSystemRights.Delete
            | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions
            | FileSystemRights.TakeOwnership)
        | GenericAll | GenericWrite;

    private static readonly SecurityIdentifier[] Trusted =
    [
        new(WellKnownSidType.LocalSystemSid, null),
        new(WellKnownSidType.BuiltinAdministratorsSid, null),
        // NT SERVICE\TrustedInstaller
        new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"),
    ];

    /// <summary>
    /// Revisa el archivo y sus carpetas, salvo los permisos de la raíz de la unidad: quien pueda modificar una
    /// carpeta podría reemplazar el programa. Devuelve false si algo no se puede comprobar o si hay un enlace.
    /// </summary>
    public static bool IsProtected(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            return false;

        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || HasLinks(path) || !IsProtected(file.GetAccessControl()))
                return false;

            for (var directory = file.Directory; directory?.Parent is not null; directory = directory.Parent)
            {
                if (!IsProtected(directory.GetAccessControl()))
                    return false;
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SystemException)
        {
            return false;
        }
    }

    /// <summary>Las carpetas superiores al destino de un enlace no se revisan, así que no se admiten enlaces.</summary>
    internal static bool HasLinks(string path)
    {
        for (var current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                return true;
        }

        return false;
    }

    private static bool IsProtected(FileSystemSecurity security) =>
        // El propietario siempre puede cambiar los permisos.
        security.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner
        && Trusted.Contains(owner)
        && security.GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Where(rule => rule.AccessControlType == AccessControlType.Allow
                // Estas reglas solo se aplican a los elementos que contiene la carpeta, que se revisan aparte.
                && !rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly)
                && ((int)rule.FileSystemRights & WriteRights) != 0)
            .All(rule => Trusted.Contains((SecurityIdentifier)rule.IdentityReference));
}
