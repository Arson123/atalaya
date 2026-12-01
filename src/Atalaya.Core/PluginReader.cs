namespace Atalaya.Core;

/// <summary>Ejecuta lectores aislados y comprueba su salida.</summary>
/// <param name="runPlugin">Ejecuta un lector aislado y devuelve su salida, o null si falla.</param>
public sealed class PluginReader(Func<string, CancellationToken, Task<string?>> runPlugin)
{
    public async Task<PluginOutput<T>?> ReadAsync<T>(string name, CancellationToken cancellationToken)
    {
        try
        {
            return await runPlugin(name, cancellationToken) is { } json ? PluginOutput.Parse<T>(json) : null;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Un fallo en un lector, sea cual sea, no debe detener a los demás; sus datos salen en Unknown.
            return null;
        }
    }
}
