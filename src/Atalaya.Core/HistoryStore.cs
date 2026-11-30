using Microsoft.Data.Sqlite;

namespace Atalaya.Core;

/// <param name="Flag">Dato adicional que depende de la fuente; en WHEA indica si el origen es la memoria.</param>
public sealed record StoredEvent(DateTimeOffset Time, int Id, bool Flag = false);

// shortcut: una conexión sin acceso concurrente; añadir sincronización si la usan varios hilos.
public sealed class HistoryStore : IDisposable
{
    /// <summary>Estos eventos no se borran: un diagnóstico fallido solo lo descarta una prueba limpia posterior.</summary>
    internal const string MemoryTestSource = "memory-test";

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
                CREATE TABLE IF NOT EXISTS events (
                    source TEXT NOT NULL,
                    time_ticks INTEGER NOT NULL,
                    event_id INTEGER NOT NULL,
                    flag INTEGER NOT NULL,
                    PRIMARY KEY (source, time_ticks, event_id, flag)
                ) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS alerts (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    time_ticks INTEGER NOT NULL,
                    component TEXT NOT NULL,
                    stable_id TEXT,
                    metric TEXT NOT NULL,
                    severity INTEGER NOT NULL,
                    explanation TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS settings (
                    key TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS last_smart (
                    disk_id TEXT PRIMARY KEY,
                    time_ticks INTEGER NOT NULL,
                    json TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS usage (
                    service TEXT NOT NULL,
                    run_start_ticks INTEGER NOT NULL,
                    version TEXT NOT NULL,
                    active_seconds TEXT NOT NULL,
                    cpu_seconds TEXT NOT NULL,
                    peak_private_bytes TEXT NOT NULL,
                    processors INTEGER NOT NULL,
                    PRIMARY KEY (service, run_start_ticks)
                );
                CREATE TABLE IF NOT EXISTS known_disks (
                    id TEXT PRIMARY KEY,
                    model TEXT,
                    is_external INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS memory_baseline (
                    position INTEGER PRIMARY KEY,
                    slot TEXT NOT NULL,
                    gigabytes TEXT NOT NULL
                );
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

    /// <summary>
    /// Borra los eventos, las alertas y las lecturas antiguas, pero conserva las pruebas de memoria y la última lectura de
    /// cada contador. Devuelve el número de lecturas borradas.
    /// </summary>
    public int DeleteBefore(DateTimeOffset cutoff)
    {
        using (var events = Command("DELETE FROM events WHERE time_ticks < $cutoff AND source <> $keep;"))
        {
            events.Parameters.AddWithValue("$cutoff", cutoff.UtcTicks);
            events.Parameters.AddWithValue("$keep", MemoryTestSource);
            events.ExecuteNonQuery();
        }

        using (var smart = Command("DELETE FROM last_smart WHERE time_ticks < $cutoff;"))
        {
            smart.Parameters.AddWithValue("$cutoff", cutoff.UtcTicks);
            smart.ExecuteNonQuery();
        }

        using (var alerts = Command("DELETE FROM alerts WHERE time_ticks < $cutoff;"))
        {
            alerts.Parameters.AddWithValue("$cutoff", cutoff.UtcTicks);
            alerts.ExecuteNonQuery();
        }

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

    /// <summary>Guarda los eventos en una sola transacción e ignora los que ya existen.</summary>
    public void SaveEvents(string source, IEnumerable<StoredEvent> events)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        using var transaction = _connection.BeginTransaction();
        foreach (var item in events)
        {
            using var command = Command("""
                INSERT OR IGNORE INTO events (source, time_ticks, event_id, flag)
                VALUES ($source, $time, $id, $flag);
                """);
            command.Transaction = transaction;
            command.Parameters.AddWithValue("$source", source);
            command.Parameters.AddWithValue("$time", item.Time.UtcTicks);
            command.Parameters.AddWithValue("$id", item.Id);
            command.Parameters.AddWithValue("$flag", item.Flag);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    public IReadOnlyList<StoredEvent> ReadEvents(string source)
    {
        using var command = Command(
            "SELECT time_ticks, event_id, flag FROM events WHERE source = $source ORDER BY time_ticks;");
        command.Parameters.AddWithValue("$source", source);

        using var reader = command.ExecuteReader();
        var events = new List<StoredEvent>();
        while (reader.Read())
        {
            events.Add(new(
                new DateTimeOffset(reader.GetInt64(0), TimeSpan.Zero), reader.GetInt32(1), reader.GetBoolean(2)));
        }

        return events;
    }

    /// <summary>
    /// Guarda el consumo acumulado de un arranque. Cada arranque ocupa una sola fila, para no sumarlo dos veces.
    /// Ignora los datos no válidos. La limpieza no borra estas filas porque la medición puede durar varios meses.
    /// </summary>
    public void SaveUsage(string service, UsageSample sample)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(service);
        if (!sample.IsValid)
            return;

        using var command = Command("""
            INSERT OR REPLACE INTO usage
                (service, run_start_ticks, version, active_seconds, cpu_seconds, peak_private_bytes, processors)
            VALUES ($service, $start, $version, $active, $cpu, $peak, $processors);
            """);
        command.Parameters.AddWithValue("$service", service);
        command.Parameters.AddWithValue("$start", sample.RunStart.UtcTicks);
        command.Parameters.AddWithValue("$version", sample.Version);
        command.Parameters.AddWithValue("$active", sample.ActiveSeconds);
        command.Parameters.AddWithValue("$cpu", sample.CpuSeconds);
        command.Parameters.AddWithValue("$peak", sample.PeakPrivateBytes);
        command.Parameters.AddWithValue("$processors", sample.Processors);
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<(string Service, UsageSample Sample)> ReadUsage(string version)
    {
        using var command = Command("""
            SELECT service, run_start_ticks, active_seconds, cpu_seconds, peak_private_bytes, processors
            FROM usage WHERE version = $version ORDER BY service, run_start_ticks;
            """);
        command.Parameters.AddWithValue("$version", version);

        using var reader = command.ExecuteReader();
        var runs = new List<(string, UsageSample)>();
        while (reader.Read())
        {
            runs.Add((reader.GetString(0), new UsageSample(
                version,
                new DateTimeOffset(reader.GetInt64(1), TimeSpan.Zero),
                reader.GetDecimal(2),
                reader.GetDecimal(3),
                reader.GetDecimal(4),
                reader.GetInt32(5))));
        }

        return runs;
    }

    /// <summary>Guarda la última lectura de un disco, para conservarla si entra en reposo y se reinicia el servicio.</summary>
    public void SaveSmartJson(string diskId, DateTimeOffset time, string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(diskId);

        using var command = Command(
            "INSERT OR REPLACE INTO last_smart (disk_id, time_ticks, json) VALUES ($id, $time, $json);");
        command.Parameters.AddWithValue("$id", diskId);
        command.Parameters.AddWithValue("$time", time.UtcTicks);
        command.Parameters.AddWithValue("$json", json);
        command.ExecuteNonQuery();
    }

    public (DateTimeOffset Time, string Json)? ReadSmartJson(string diskId)
    {
        using var command = Command("SELECT time_ticks, json FROM last_smart WHERE disk_id = $id;");
        command.Parameters.AddWithValue("$id", diskId);

        using var reader = command.ExecuteReader();
        return reader.Read()
            ? (new DateTimeOffset(reader.GetInt64(0), TimeSpan.Zero), reader.GetString(1))
            : null;
    }

    /// <summary>Recuerda los discos que tienen ID, para detectar si falta alguno incluso después de reiniciar.</summary>
    public void SaveKnownDisks(IEnumerable<WindowsDiskInput> disks)
    {
        using var transaction = _connection.BeginTransaction();
        foreach (var disk in disks.Where(d => d.Id is not null))
        {
            using var command = Command(
                "INSERT OR REPLACE INTO known_disks (id, model, is_external) VALUES ($id, $model, $external);");
            command.Transaction = transaction;
            command.Parameters.AddWithValue("$id", disk.Id);
            command.Parameters.AddWithValue("$model", (object?)disk.Model ?? DBNull.Value);
            command.Parameters.AddWithValue("$external", disk.IsExternal == true);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    public IReadOnlyList<WindowsDiskInput> ReadKnownDisks()
    {
        using var command = Command("SELECT id, model, is_external FROM known_disks ORDER BY id;");
        using var reader = command.ExecuteReader();
        var disks = new List<WindowsDiskInput>();
        while (reader.Read())
        {
            disks.Add(new(
                reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), null, reader.GetBoolean(2)));
        }

        return disks;
    }

    /// <summary>Deja de esperar un disco. Solo debe usarse si un administrador acepta que se retiró.</summary>
    public bool ForgetDisk(string id)
    {
        using var command = Command("DELETE FROM known_disks WHERE id = $id;");
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>Devuelve los módulos de referencia, o null si aún no se han guardado.</summary>
    public IReadOnlyList<MemoryModule>? ReadMemoryBaseline()
    {
        using var command = Command("SELECT slot, gigabytes FROM memory_baseline ORDER BY position;");
        using var reader = command.ExecuteReader();
        var modules = new List<MemoryModule>();
        while (reader.Read())
            modules.Add(new(reader.GetString(0), reader.GetDecimal(1)));
        return modules.Count > 0 ? modules : null;
    }

    public void SaveMemoryBaseline(IReadOnlyList<MemoryModule> modules)
    {
        if (modules.Count == 0)
            throw new ArgumentException("La referencia debe tener al menos un módulo.", nameof(modules));

        // Con la transacción, un fallo al guardar no borra la referencia anterior.
        using var transaction = _connection.BeginTransaction();
        using (var delete = Command("DELETE FROM memory_baseline;"))
        {
            delete.Transaction = transaction;
            delete.ExecuteNonQuery();
        }

        for (var position = 0; position < modules.Count; position++)
        {
            using var insert = Command(
                "INSERT INTO memory_baseline (position, slot, gigabytes) VALUES ($position, $slot, $gigabytes);");
            insert.Transaction = transaction;
            insert.Parameters.AddWithValue("$position", position);
            insert.Parameters.AddWithValue("$slot", modules[position].Slot);
            insert.Parameters.AddWithValue("$gigabytes", modules[position].Gigabytes);
            insert.ExecuteNonQuery();
        }

        transaction.Commit();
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

    public IReadOnlyList<(string Id, string Metric, AlertState State)> ReadAlertStates()
    {
        using var command = Command("""
            SELECT component_id, metric, active, ok_cycles, unknown_cycles, known_cycles, unknown_notified
            FROM alert_states;
            """);
        using var reader = command.ExecuteReader();
        var states = new List<(string, string, AlertState)>();
        while (reader.Read())
        {
            states.Add((reader.GetString(0), reader.GetString(1), new(
                (HealthStatus)reader.GetInt32(2),
                reader.GetInt32(3),
                reader.GetInt32(4),
                reader.GetInt32(5),
                reader.GetBoolean(6))));
        }

        return states;
    }

    /// <summary>Devuelve las últimas alertas, de la más antigua a la más reciente.</summary>
    public IReadOnlyList<SnapshotAlert> ReadAlerts(int count = 50)
    {
        using var command = Command("""
            SELECT id, time_ticks, component, stable_id, metric, severity, explanation FROM
                (SELECT * FROM alerts ORDER BY id DESC LIMIT $count)
            ORDER BY id;
            """);
        command.Parameters.AddWithValue("$count", count);

        using var reader = command.ExecuteReader();
        var alerts = new List<SnapshotAlert>();
        while (reader.Read())
        {
            alerts.Add(new(
                reader.GetInt64(0),
                new DateTimeOffset(reader.GetInt64(1), TimeSpan.Zero),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetString(4),
                (HealthStatus)reader.GetInt32(5),
                reader.GetString(6)));
        }

        return alerts;
    }

    public string? ReadSetting(string key)
    {
        using var command = Command("SELECT value FROM settings WHERE key = $key;");
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() as string;
    }

    public void SaveSetting(string key, string value)
    {
        using var command = Command("INSERT OR REPLACE INTO settings (key, value) VALUES ($key, $value);");
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Guarda el estado y, si la hay, la alerta en una sola transacción, para que un corte no haga que la alerta se
    /// pierda ni se repita. El Id de la alerta se asigna al guardarla.
    /// </summary>
    public void SaveAlertState(string componentId, string metric, AlertState state, SnapshotAlert? alert = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(componentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(metric);

        using var transaction = _connection.BeginTransaction();
        if (alert is not null)
        {
            using var insert = Command("""
                INSERT INTO alerts (time_ticks, component, stable_id, metric, severity, explanation)
                VALUES ($time, $component, $stableId, $metric, $severity, $explanation);
                """);
            insert.Transaction = transaction;
            insert.Parameters.AddWithValue("$time", alert.Time.UtcTicks);
            insert.Parameters.AddWithValue("$component", alert.Component);
            insert.Parameters.AddWithValue("$stableId", (object?)alert.StableId ?? DBNull.Value);
            insert.Parameters.AddWithValue("$metric", alert.Metric);
            insert.Parameters.AddWithValue("$severity", (int)alert.Severity);
            insert.Parameters.AddWithValue("$explanation", alert.Explanation);
            insert.ExecuteNonQuery();
        }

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
        command.Transaction = transaction;
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    public void Dispose() => _connection.Dispose();

    private SqliteCommand Command(string sql)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        return command;
    }
}
