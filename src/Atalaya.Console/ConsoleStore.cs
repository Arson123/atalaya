using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Atalaya.Core;
using Microsoft.Data.Sqlite;

namespace Atalaya.Console;

/// <param name="LastReceived">Null si nunca envió nada.</param>
/// <param name="Snapshot">Último estado recibido, en JSON, o null.</param>
internal sealed record AgentInfo(
    string Name, string Lote, DateTimeOffset Created, bool Revoked, DateTimeOffset? LastReceived, string? Snapshot);

/// <summary>Equipos, tokens y último estado de cada uno. Solo guarda el SHA-256 de cada token.</summary>
internal sealed class ConsoleStore : IDisposable
{
    private const int MaxNameLength = 64;

    private readonly SqliteConnection _connection;

    public ConsoleStore(string path)
    {
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        _connection.Open();
        Execute("""
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS agents (
                name TEXT PRIMARY KEY, lote TEXT NOT NULL, token_hash TEXT NOT NULL, created_ticks INTEGER NOT NULL,
                revoked INTEGER NOT NULL DEFAULT 0, received_ticks INTEGER, snapshot TEXT);
            """);
    }

    public void Dispose() => _connection.Dispose();

    /// <summary>Da de alta un equipo y devuelve su token, que no se guarda. Un equipo revocado recibe uno nuevo.</summary>
    public string AddAgent(string name, string lote, DateTimeOffset now)
    {
        Validate(name, nameof(name));
        Validate(lote, nameof(lote));
        if (Agents().FirstOrDefault(a => a.Name == name) is { Revoked: false })
            throw new InvalidOperationException($"Ya existe un equipo llamado «{name}». Revócalo antes de darlo de alta otra vez.");

        var token = ConsoleToken.Generate();
        using var command = Command("""
            INSERT INTO agents (name, lote, token_hash, created_ticks) VALUES ($name, $lote, $hash, $now)
            ON CONFLICT(name) DO UPDATE SET lote = $lote, token_hash = $hash, created_ticks = $now, revoked = 0,
                received_ticks = NULL, snapshot = NULL;
            """);
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$lote", lote);
        command.Parameters.AddWithValue("$hash", Hash(token));
        command.Parameters.AddWithValue("$now", now.UtcTicks);
        command.ExecuteNonQuery();
        return token;
    }

    public bool Revoke(string name)
    {
        using var command = Command("UPDATE agents SET revoked = 1 WHERE name = $name AND revoked = 0;");
        command.Parameters.AddWithValue("$name", name);
        return command.ExecuteNonQuery() == 1;
    }

    /// <summary>Devuelve el equipo del token, o null si no existe o está revocado. Compara en tiempo constante.</summary>
    public string? Authenticate(string token)
    {
        if (!ConsoleToken.IsValid(token))
            return null;

        var hash = Convert.FromHexString(Hash(token));
        string? match = null;
        using var command = Command("SELECT name, token_hash FROM agents WHERE revoked = 0;");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            // Se recorren todos, para que el tiempo no indique cuál coincide.
            if (CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(reader.GetString(1))))
                match = reader.GetString(0);
        }

        return match;
    }

    public DateTimeOffset? LastReceived(string name) =>
        Agents().FirstOrDefault(a => a.Name == name)?.LastReceived;

    public void Save(string name, string snapshotJson, DateTimeOffset received)
    {
        using var command = Command("UPDATE agents SET received_ticks = $received, snapshot = $json WHERE name = $name;");
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$received", received.UtcTicks);
        command.Parameters.AddWithValue("$json", snapshotJson);
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<AgentInfo> Agents()
    {
        using var command = Command(
            "SELECT name, lote, created_ticks, revoked, received_ticks, snapshot FROM agents ORDER BY name;");
        using var reader = command.ExecuteReader();
        var agents = new List<AgentInfo>();
        while (reader.Read())
        {
            agents.Add(new(
                reader.GetString(0),
                reader.GetString(1),
                new DateTimeOffset(reader.GetInt64(2), TimeSpan.Zero),
                reader.GetInt64(3) == 1,
                reader.IsDBNull(4) ? null : new DateTimeOffset(reader.GetInt64(4), TimeSpan.Zero),
                reader.IsDBNull(5) ? null : reader.GetString(5)));
        }

        return agents;
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static void Validate(string value, string field)
    {
        if (value.Length is 0 or > MaxNameLength || value.Any(char.IsControl) || value.Trim() != value)
            throw new ArgumentException($"El {field} debe tener entre 1 y {MaxNameLength} caracteres, sin espacios al principio o al final ni caracteres de control.", field);
    }

    private void Execute(string sql)
    {
        using var command = Command(sql);
        command.ExecuteNonQuery();
    }

    private SqliteCommand Command(string sql)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        return command;
    }
}
