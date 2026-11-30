namespace Atalaya.Core;

/// <summary>Resultado de un lector aislado. Si Value es null, el lector terminó, pero no pudo leer la fuente.</summary>
public sealed record PluginOutput<T>(T? Value);

public static class PluginOutput
{
    public static string ToJson<T>(T value) => StrictJson.Serialize(new PluginOutput<T>(value));

    /// <summary>Devuelve null si la salida del lector no es válida.</summary>
    public static PluginOutput<T>? Parse<T>(string json) => StrictJson.Parse<PluginOutput<T>>(json);
}
