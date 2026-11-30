using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Atalaya.Core;

public sealed record ProcessResult(int ExitCode, string Output);

/// <summary>Ejecuta un programa sin intérprete de comandos, con límites de tiempo y de salida.</summary>
public static class ProcessRunner
{
    /// <summary>Devuelve null si el programa no se inicia, agota el tiempo o genera demasiada salida.</summary>
    public static async Task<ProcessResult?> RunAsync(
        string path,
        IEnumerable<string> arguments,
        TimeSpan timeout,
        int maxCharacters = 4_000_000,
        CancellationToken cancellationToken = default)
    {
        // Una ruta relativa permitiría ejecutar otro programa con el mismo nombre.
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException("La ruta del programa debe ser absoluta.", nameof(path));

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(path, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
            },
        };

        try
        {
            process.Start();
        }
        catch (Win32Exception)
        {
            return null;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            // WaitAsync deja de esperar aunque un controlador bloqueado impida cerrar el proceso.
            var output = await ReadAsync(process.StandardOutput, maxCharacters).WaitAsync(limit.Token);
            if (output is null)
                return null;

            await process.WaitForExitAsync(limit.Token);
            return new ProcessResult(process.ExitCode, output);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            Stop(process);
        }
    }

    private static async Task<string?> ReadAsync(StreamReader reader, int maxCharacters)
    {
        var output = new StringBuilder();
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer)) > 0)
        {
            if (output.Length + read > maxCharacters)
                return null;
            output.Append(buffer, 0, read);
        }

        return output.ToString();
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or AggregateException)
        {
            // El proceso ya terminó o Windows no puede cerrarlo; en ambos casos se sigue con el resto.
        }
    }
}
