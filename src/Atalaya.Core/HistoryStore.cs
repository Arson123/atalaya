using Microsoft.Data.Sqlite;

namespace Atalaya.Core;

// shortcut: una conexión sin acceso concurrente; añadir sincronización si la usan varios hilos.
public sealed class HistoryStore : IDisposable
{
    private readonly SqliteConnection _connection;

    public HistoryStore(string path)
    {
        // Sin pooling, el archivo se libera al cerrar el servicio.
        _connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        try
        {
            _connection.Open();
            using var command = Command("""
                CREATE TABLE IF NOT EXISTS counter_samples (
                    component_id TEXT NOT NULL,
                    metric TEXT NOT NULL,
                    time_ms INTEGER NOT NULL,
                    value TEXT NOT NULL,
                    PRIMARY KEY (component_id, metric, time_ms)
                ) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS alert_states (
                    component_id TEXT NOT NULL,
                    metric TEXT NOT NULL,
                    active INTEGER NOT NULL,
                    ok_cycles INTEGER NOT NULL,
                    unknown_cycles INTEGER NOT NULL,
                    known_cycles INTEGER NOT NULL,
                    unknown_notified INTEGER NOT NULL,
                    PRIMARY KEY (component_id, metric)
                ) WITHOUT ROWID;
                """);
            command.ExecuteNonQuery();
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    public void Add(string componentId, string metric, CounterSample sample)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(componentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(metric);

        using var command = Command("""
            INSERT INTO counter_samples (component_id, metric, time_ms, value)
            VALUES ($component, $metric, $time, $value)
            ON CONFLICT (component_id, metric, time_ms) DO UPDATE SET value = excluded.value;
            """);
        command.Parameters.AddWithValue("$component", componentId);
        command.Parameters.AddWithValue("$metric", metric);
        command.Parameters.AddWithValue("$time", sample.Time.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$value", sample.Value);
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<CounterSample> Read(string componentId, string metric)
    {
        using var command = Command("""
            SELECT time_ms, value FROM counter_samples
            WHERE component_id = $component AND metric = $metric
            ORDER BY time_ms;
            """);
        command.Parameters.AddWithValue("$component", componentId);
        command.Parameters.AddWithValue("$metric", metric);

        using var reader = command.ExecuteReader();
        var samples = new List<CounterSample>();
        while (reader.Read())
            samples.Add(new(DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0)), reader.GetDecimal(1)));
        return samples;
    }

    /// <summary>Borra las lecturas antiguas, pero conserva la última de cada contador como referencia.</summary>
    public int DeleteBefore(DateTimeOffset cutoff)
    {
        using var command = Command("""
            DELETE FROM counter_samples
            WHERE time_ms < $cutoff
              AND EXISTS (
                SELECT 1 FROM counter_samples AS newer
                WHERE newer.component_id = counter_samples.component_id
                  AND newer.metric = counter_samples.metric
                  AND newer.time_ms > counter_samples.time_ms);
            """);
        command.Parameters.AddWithValue("$cutoff", cutoff.ToUnixTimeMilliseconds());
        return command.ExecuteNonQuery();
    }

    public AlertState ReadAlertState(string componentId, string metric)
    {
        using var command = Command("""
            SELECT active, ok_cycles, unknown_cycles, known_cycles, unknown_notified FROM alert_states
            WHERE component_id = $component AND metric = $metric;
            """);
        command.Parameters.AddWithValue("$component", componentId);
        command.Parameters.AddWithValue("$metric", metric);

        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new(
                (HealthStatus)reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetInt32(2),
                reader.GetInt32(3),
                reader.GetBoolean(4))
            : AlertState.Initial;
    }

    public void SaveAlertState(string componentId, string metric, AlertState state)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(componentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(metric);

        using var command = Command("""
            INSERT OR REPLACE INTO alert_states
                (component_id, metric, active, ok_cycles, unknown_cycles, known_cycles, unknown_notified)
            VALUES ($component, $metric, $active, $ok, $unknown, $known, $notified);
            """);
        command.Parameters.AddWithValue("$component", componentId);
        command.Parameters.AddWithValue("$metric", metric);
        command.Parameters.AddWithValue("$active", (int)state.Active);
        command.Parameters.AddWithValue("$ok", state.OkCycles);
        command.Parameters.AddWithValue("$unknown", state.UnknownCycles);
        command.Parameters.AddWithValue("$known", state.KnownCycles);
        command.Parameters.AddWithValue("$notified", state.UnknownNotified);
        command.ExecuteNonQuery();
    }

    public void Dispose() => _connection.Dispose();

    private SqliteCommand Command(string sql)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        return command;
    }
}
