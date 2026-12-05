using System.Security.Principal;

namespace Atalaya.Tests;

/// <summary>
/// Prueba lo que pasa sin permisos de administrador. Se omite si las pruebas se ejecutan como administrador, como en
/// las máquinas Windows de GitHub, donde su premisa no se cumple.
/// </summary>
public sealed class NotAdminFactAttribute : FactAttribute
{
    public static bool IsAdmin { get; } =
        new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public NotAdminFactAttribute()
    {
        if (IsAdmin)
            Skip = "Solo tiene sentido sin permisos de administrador.";
    }
}
