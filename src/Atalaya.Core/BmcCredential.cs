using System.Text;

namespace Atalaya.Core;

/// <summary>Usuario y contraseña del BMC. Nunca se guarda en la configuración ni se escribe en los registros.</summary>
public sealed record BmcCredential(string User, string Password)
{
    private const int MaxLength = 256;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Evita que la contraseña aparezca en un mensaje o en un registro por accidente.</summary>
    public override string ToString() => $"BmcCredential {{ User = {User}, Password = *** }}";

    /// <summary>Devuelve el motivo por el que no se puede guardar, o null.</summary>
    public static string? Problem(string user, string password) =>
        user.Length == 0 || password.Length == 0 ? "el usuario y la contraseña no pueden estar vacíos"
        : user.Length > MaxLength || password.Length > MaxLength ? $"el usuario y la contraseña tienen como máximo {MaxLength} caracteres"
        : user.AsSpan().ContainsAny('\r', '\n') || password.AsSpan().ContainsAny('\r', '\n')
            ? "el usuario y la contraseña no pueden tener saltos de línea"
        : null;

    /// <summary>Formato «usuario\ncontraseña» en UTF-8, como se guarda en el almacén del sistema.</summary>
    public byte[] ToBytes() => StrictUtf8.GetBytes($"{User}\n{Password}");

    /// <summary>Devuelve null si los datos no son válidos.</summary>
    public static BmcCredential? Parse(ReadOnlySpan<byte> utf8)
    {
        string text;
        try
        {
            text = StrictUtf8.GetString(utf8);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        var separator = text.IndexOf('\n');
        if (separator < 0)
            return null;

        var credential = new BmcCredential(text[..separator], text[(separator + 1)..]);
        return Problem(credential.User, credential.Password) is null ? credential : null;
    }
}
