using System.Text.Json;
using System.Text.Json.Serialization;

namespace Atalaya.Core;

/// <summary>JSON para pasar datos entre procesos. Si falta un dato o no se reconoce, rechaza todo el contenido.</summary>
internal static class StrictJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false), new SourceValueConverter() },
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <summary>Devuelve null si el contenido no es válido.</summary>
    public static T? Parse<T>(string json)
        where T : class
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return HasNullInArray(document.RootElement) ? null : JsonSerializer.Deserialize<T>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // System.Text.Json no comprueba los valores null dentro de las listas.
    private static bool HasNullInArray(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Array => element.EnumerateArray()
            .Any(item => item.ValueKind == JsonValueKind.Null || HasNullInArray(item)),
        JsonValueKind.Object => element.EnumerateObject().Any(property => HasNullInArray(property.Value)),
        _ => false,
    };

    /// <summary>Formatos: {"value":1}, {"notSupported":true} o {} si falló la lectura.</summary>
    private sealed class SourceValueConverter : JsonConverter<SourceValue>
    {
        private const string ValueName = "value";
        private const string NotSupportedName = "notSupported";

        public override SourceValue Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new JsonException("El valor no es válido.");

            var properties = document.RootElement.EnumerateObject().ToList();
            if (properties.Count == 0)
                return SourceValue.Failed;

            if (properties.Count == 1)
            {
                var (name, value) = (properties[0].Name, properties[0].Value);
                if (name == ValueName && value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number))
                    return number;
                if (name == NotSupportedName && value.ValueKind == JsonValueKind.True)
                    return SourceValue.NotSupported;
            }

            throw new JsonException("El valor no es válido.");
        }

        public override void Write(Utf8JsonWriter writer, SourceValue value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            if (value.Value is { } number)
                writer.WriteNumber(ValueName, number);
            else if (value.IsNotSupported)
                writer.WriteBoolean(NotSupportedName, true);
            writer.WriteEndObject();
        }
    }
}
