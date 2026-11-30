using System.Text;

namespace Atalaya.Core;

public static class BoundedText
{
    /// <summary>Lee todo el texto, o devuelve null si supera el límite.</summary>
    public static async Task<string?> ReadAsync(
        TextReader reader, int maxCharacters, CancellationToken cancellationToken = default)
    {
        var output = new StringBuilder();
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (output.Length + read > maxCharacters)
                return null;
            output.Append(buffer, 0, read);
        }

        return output.ToString();
    }
}
