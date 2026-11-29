using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Atalaya.Core;

/// <summary>Registro JSON Lines, con un archivo por día (UTC).</summary>
public static class JsonLog
{
    private const string Prefix = "atalaya-";
    private const string DateFormat = "yyyyMMdd";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        // El registro no se inserta en HTML, así que se conservan las tildes y los símbolos.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    public static void Append(string directory, Reading reading)
    {
        Directory.CreateDirectory(directory);
        var date = reading.Context.Timestamp.UtcDateTime.ToString(DateFormat, CultureInfo.InvariantCulture);
        File.AppendAllText(
            Path.Combine(directory, $"{Prefix}{date}.jsonl"), JsonSerializer.Serialize(reading, Options) + "\n");
    }

    public static void DeleteBefore(string directory, DateTimeOffset cutoff)
    {
        var firstDay = DateOnly.FromDateTime(cutoff.UtcDateTime);
        foreach (var path in Directory.EnumerateFiles(directory, $"{Prefix}*.jsonl"))
        {
            var date = Path.GetFileNameWithoutExtension(path)[Prefix.Length..];
            if (DateOnly.TryParseExact(date, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                && day < firstDay)
            {
                File.Delete(path);
            }
        }
    }
}
