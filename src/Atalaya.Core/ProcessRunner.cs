using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Atalaya.Core;

public sealed record ProcessResult(int ExitCode, string Output);

/// <summary>Ejecuta un programa sin intérprete de comandos, con límites de tiempo y de salida.</summary>
public static class ProcessRunner
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(1);

    // Un controlador bloqueado puede impedir que Windows cierre un proceso. Si se abriera otro en cada ciclo, se
    // acumularían hasta agotar la memoria.
    // shortcut: solo se recuerdan mientras el servicio esté activo; guardarlos si se reinicia a menudo.
    private static readonly ConcurrentDictionary<string, Process> Stuck = new();

    /// <summary>
    /// Devuelve null si el programa no se inicia, agota el tiempo o genera demasiada salida. También si sigue abierto
    /// el mismo comando de una ejecución anterior que Windows no pudo cerrar.
    /// </summary>
    public static Task<ProcessResult?> RunAsync(
        string path,
        IEnumerable<string> arguments,
        TimeSpan timeout,
        int maxCharacters = 4_000_000,
        CancellationToken cancellationToken = default) =>
        RunAsync(path, arguments, timeout, maxCharacters, Stop, cancellationToken);

    /// <param name="stop">Cierra el proceso; las pruebas lo cambian para simular uno que no se puede cerrar.</param>
    internal static async Task<ProcessResult?> RunAsync(
        string path,
        IEnumerable<string> arguments,
        TimeSpan timeout,
        int maxCharacters,
        Action<Process> stop,
        CancellationToken cancellationToken)
    {
        // Una ruta relativa permitiría ejecutar otro programa con el mismo nombre.
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException("La ruta del programa debe ser absoluta.", nameof(path));

        string[] command = [path, .. arguments];
        // Los argumentos de Windows no pueden contener este carácter.
        var key = string.Join('\0', command);
        if (Stuck.TryGetValue(key, out var previous))
        {
            if (!previous.HasExited)
                return null;

            if (Stuck.TryRemove(key, out _))
                previous.Dispose();
        }

        var process = new Process
        {
            StartInfo = new ProcessStartInfo(path, command[1..])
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
            process.Dispose();
            return null;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            // WaitAsync deja de esperar aunque un controlador bloqueado impida cerrar el proceso.
            var output = await BoundedText.ReadAsync(process.StandardOutput, maxCharacters).WaitAsync(limit.Token);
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
            stop(process);
            // Si sigue abierto, se conserva para saber cuándo termina.
            if (process.WaitForExit(StopTimeout) || !Stuck.TryAdd(key, process))
                process.Dispose();
        }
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
