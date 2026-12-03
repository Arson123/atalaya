using System.Text;

namespace Atalaya.Core;

/// <summary>Pide la credencial del BMC. La contraseña nunca se muestra ni se acepta como argumento.</summary>
public static class BmcCredentialPrompt
{
    /// <param name="readUser">Lee el usuario.</param>
    /// <param name="readPassword">Lee la contraseña sin mostrarla.</param>
    /// <returns>La credencial, o el motivo por el que no es válida, que nunca incluye la contraseña.</returns>
    public static (BmcCredential? Credential, string? Problem) Read(Func<string?> readUser, Func<string?> readPassword)
    {
        var user = readUser()?.Trim();
        var password = readPassword();
        if (user is null || password is null)
            return (null, "no se recibieron el usuario y la contraseña");

        return BmcCredential.Problem(user, password) is { } problem
            ? (null, problem)
            : (new BmcCredential(user, password), null);
    }

    /// <summary>Lee de la consola. Si la entrada no es una terminal, lee dos líneas: usuario y contraseña.</summary>
    public static (BmcCredential? Credential, string? Problem) ReadFromConsole() => Read(
        () =>
        {
            if (!Console.IsInputRedirected)
                Console.Error.Write("Usuario del BMC: ");
            return Console.ReadLine();
        },
        () => ReadHiddenLine("Contraseña del BMC (no se muestra): "));

    /// <summary>Lee una línea sin mostrarla; si la entrada no es una terminal, la lee tal cual.</summary>
    public static string? ReadHiddenLine(string prompt)
    {
        if (Console.IsInputRedirected)
            return Console.ReadLine();

        Console.Error.Write(prompt);
        var text = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
                break;
            if (key.Key == ConsoleKey.Backspace)
            {
                if (text.Length > 0)
                    text.Length--;
            }
            else if (!char.IsControl(key.KeyChar))
            {
                text.Append(key.KeyChar);
            }
        }

        Console.Error.WriteLine();
        return text.ToString();
    }
}
