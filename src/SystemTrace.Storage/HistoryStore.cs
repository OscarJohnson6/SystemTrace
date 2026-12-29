using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using SystemTrace.Core.Models;

namespace SystemTrace.Storage;

/// <summary>A saved configuration snapshot's identity, without loading its contents.</summary>
public sealed record SnapshotEntry(long Id, DateTimeOffset TakenAt);

/// <summary>
/// The local history database. It keeps every collected event (so history survives Windows
/// rotating its logs), configuration snapshots, user notes and finding resolutions.
/// Incidents and findings are not stored: they are recomputed from the stored events, so
/// improving the analysis also improves how old history is interpreted.
/// </summary>
/// <remarks>Calls are synchronous: SQLite is in-process and Microsoft.Data.Sqlite's async methods run synchronously anyway.</remarks>
public sealed class HistoryStore : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    // Each entry upgrades the schema by one version; PRAGMA user_version records how many have run.
    // Never edit an entry once released: add a new one.
    private static readonly string[] Migrations =
    [
        """
        CREATE TABLE events (
            id INTEGER PRIMARY KEY,
            provider TEXT NOT NULL,
            channel TEXT NOT NULL,
            event_id INTEGER NOT NULL,
            record_id INTEGER,
            timestamp_utc_ticks INTEGER NOT NULL,
            offset_minutes INTEGER NOT NULL,
            severity TEXT NOT NULL,
            kind TEXT NOT NULL,
            subject TEXT,
            detail TEXT,
            file_path TEXT,
            bug_check_json TEXT,
            power_button_pressed INTEGER NOT NULL,
            message TEXT,
            data_json TEXT NOT NULL,
            imported_utc_ticks INTEGER NOT NULL,
            UNIQUE (channel, record_id, timestamp_utc_ticks)
        );
        CREATE INDEX events_by_time ON events (timestamp_utc_ticks);

        CREATE TABLE snapshots (
            id INTEGER PRIMARY KEY,
            taken_utc_ticks INTEGER NOT NULL,
            offset_minutes INTEGER NOT NULL,
            content_hash TEXT NOT NULL,
            json TEXT NOT NULL
        );

        CREATE TABLE notes (
            id INTEGER PRIMARY KEY,
            at_utc_ticks INTEGER NOT NULL,
            offset_minutes INTEGER NOT NULL,
            text TEXT NOT NULL
        );

        CREATE TABLE resolutions (
            finding_key TEXT PRIMARY KEY,
            resolved_utc_ticks INTEGER NOT NULL,
            offset_minutes INTEGER NOT NULL,
            note TEXT
        );
        """,

        // 2: live recording. One row per sample holding all of that moment's metrics as JSON:
        // the set of metrics varies by machine (number of disks, GPU present), so fixed columns don't fit.
        """
        CREATE TABLE recording_sessions (
            id INTEGER PRIMARY KEY,
            started_utc_ticks INTEGER NOT NULL,
            offset_minutes INTEGER NOT NULL,
            stopped_utc_ticks INTEGER,
            interval_ms INTEGER NOT NULL,
            sample_count INTEGER NOT NULL DEFAULT 0
        );

        CREATE TABLE samples (
            session_id INTEGER NOT NULL REFERENCES recording_sessions (id),
            utc_ticks INTEGER NOT NULL,
            offset_minutes INTEGER NOT NULL,
            values_json TEXT NOT NULL
        );
        CREATE INDEX samples_by_time ON samples (utc_ticks);
        """,

        // 3: ignoring findings (not just resolving them), hardware test results, and stored settings
        // such as which event catalog the history was collected with.
        """
        ALTER TABLE resolutions ADD COLUMN kind TEXT NOT NULL DEFAULT 'Resolved';
        ALTER TABLE events ADD COLUMN test_json TEXT;
        CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
        """,

        // 4: crash dump analyses, kept after Windows deletes the dump. The debugger's full output is kept as evidence.
        """
        CREATE TABLE dump_analyses (
            file_name TEXT PRIMARY KEY,
            analyzed_utc_ticks INTEGER NOT NULL,
            json TEXT NOT NULL,
            debugger_output TEXT
        );
        """,

        // 5: what an update, driver, service or program event changed.
        "ALTER TABLE events ADD COLUMN change_json TEXT;",

        // 6: inventory scans (drivers, programs, updates, services, startup entries), one JSON document each.
        """
        CREATE TABLE inventory_snapshots (
            id INTEGER PRIMARY KEY,
            taken_utc_ticks INTEGER NOT NULL,
            offset_minutes INTEGER NOT NULL,
            json TEXT NOT NULL
        );
        """,

        // 7: the busiest programs during a recording, every few seconds; one JSON list per sample.
        """
        CREATE TABLE process_samples (
            session_id INTEGER NOT NULL REFERENCES recording_sessions (id),
            utc_ticks INTEGER NOT NULL,
            offset_minutes INTEGER NOT NULL,
            json TEXT NOT NULL
        );
        CREATE INDEX process_samples_by_time ON process_samples (utc_ticks);
        """,

        // 8: the periods each system log was collected for, so a time nothing is known about isn't mistaken for a quiet one.
        """
        CREATE TABLE log_coverage (
            id INTEGER PRIMARY KEY,
            channel TEXT NOT NULL,
            from_utc_ticks INTEGER NOT NULL,
            to_utc_ticks INTEGER NOT NULL
        );
        """,

        // 9: each message and data text once. A repeating error stores the same ones thousands of times.
        """
        CREATE TABLE event_texts (id INTEGER PRIMARY KEY, text TEXT NOT NULL UNIQUE);
        INSERT OR IGNORE INTO event_texts (text) SELECT message FROM events WHERE message IS NOT NULL;
        INSERT OR IGNORE INTO event_texts (text) SELECT data_json FROM events;
        ALTER TABLE events ADD COLUMN message_id INTEGER REFERENCES event_texts (id);
        ALTER TABLE events ADD COLUMN data_id INTEGER REFERENCES event_texts (id);
        UPDATE events SET
            message_id = (SELECT id FROM event_texts WHERE text = events.message),
            data_id = (SELECT id FROM event_texts WHERE text = events.data_json);
        ALTER TABLE events DROP COLUMN message;
        ALTER TABLE events DROP COLUMN data_json;
        """,

        // 10: deep scans as each item once plus its changes; see ScanItems. MoveScans then moves what earlier scans hold.
        """
        CREATE TABLE inventory_items (
            id INTEGER PRIMARY KEY,
            category TEXT NOT NULL,
            key TEXT NOT NULL,
            copy INTEGER NOT NULL,
            first_scan_id INTEGER NOT NULL REFERENCES inventory_snapshots (id),
            json TEXT NOT NULL,
            UNIQUE (category, key, copy)
        );
        CREATE TABLE inventory_changes (
            id INTEGER PRIMARY KEY,
            item_id INTEGER NOT NULL REFERENCES inventory_items (id),
            scan_id INTEGER NOT NULL REFERENCES inventory_snapshots (id),
            kind TEXT NOT NULL,
            json TEXT
        );
        CREATE INDEX inventory_changes_by_item ON inventory_changes (item_id, scan_id);
        """,

        // 11: AUTOINCREMENT, so the number of a deleted recording or scan is never given to a new one: it may be in an
        // export or a note. SQLite can't add it to an existing table, so both are rebuilt.
        """
        CREATE TABLE recording_sessions_new (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            started_utc_ticks INTEGER NOT NULL,
            offset_minutes INTEGER NOT NULL,
            stopped_utc_ticks INTEGER,
            interval_ms INTEGER NOT NULL,
            sample_count INTEGER NOT NULL DEFAULT 0
        );
        INSERT INTO recording_sessions_new (id, started_utc_ticks, offset_minutes, stopped_utc_ticks, interval_ms, sample_count)
            SELECT id, started_utc_ticks, offset_minutes, stopped_utc_ticks, interval_ms, sample_count FROM recording_sessions;
        DROP TABLE recording_sessions;
        ALTER TABLE recording_sessions_new RENAME TO recording_sessions;

        CREATE TABLE inventory_snapshots_new (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            taken_utc_ticks INTEGER NOT NULL,
            offset_minutes INTEGER NOT NULL,
            json TEXT NOT NULL
        );
        INSERT INTO inventory_snapshots_new (id, taken_utc_ticks, offset_minutes, json)
            SELECT id, taken_utc_ticks, offset_minutes, json FROM inventory_snapshots;
        DROP TABLE inventory_snapshots;
        ALTER TABLE inventory_snapshots_new RENAME TO inventory_snapshots;
        """,
    ];

    /// <summary>The last migration that leaves the file with a lot of free space.</summary>
    private const int LastShrinkingVersion = 10;

    private const int ScanItemsVersion = 10;

    private static readonly string[] EventParameterNames =
    [
        "$provider", "$channel", "$eventId", "$recordId", "$ticks", "$offset", "$severity", "$kind",
        "$subject", "$detail", "$filePath", "$bugCheck", "$powerButton", "$message", "$data", "$imported", "$test", "$change",
    ];

    private readonly SqliteConnection _connection;

    private HistoryStore(SqliteConnection connection, string path)
    {
        _connection = connection;
        DatabasePath = path;
    }

    public string DatabasePath { get; }

    /// <summary>%LOCALAPPDATA%\SystemTrace\history.db on Windows, ~/.local/share/SystemTrace/history.db on Linux.</summary>
    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemTrace", "history.db");

    /// <exception cref="IOException">The database can't be opened or written, with a message fit to show the user.</exception>
    public static HistoryStore Open(string path)
    {
        var fullPath = Path.GetFullPath(path);
        try
        {
            return OpenCore(fullPath);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SqliteException { SqliteErrorCode: CannotOpen or ReadOnly or IoError })
        {
            throw new IOException($"Can't open the history database {fullPath}. Check that you're allowed to write to that folder, and that its drive isn't read-only or failing.", ex);
        }
    }

    // SQLite's result codes: https://www.sqlite.org/rescode.html
    private const int ReadOnly = 8;
    private const int IoError = 10;
    private const int Full = 13;
    private const int CannotOpen = 14;

    /// <summary>
    /// Set when this is a copy in memory because the real history can't be saved to: says so, in words for the user.
    /// Everything works on the copy, and is gone when it's closed. Never report something as saved then.
    /// </summary>
    public string? NotSavedNotice { get; private init; }

    /// <summary>For showing what's stored, also when it can't be written to: then it's a copy in memory.</summary>
    /// <exception cref="IOException">It can't be read either.</exception>
    public static HistoryStore OpenForReading(string path)
    {
        try
        {
            return Open(path);
        }
        catch (IOException)
        {
            return OpenCopy(Path.GetFullPath(path));
        }
    }

    /// <summary>
    /// For adding what's new and showing the result. A drive that just failed can let a file be opened for writing and
    /// refuse every write, so this tries a real one. If that fails, the new information goes into a copy in memory: the
    /// moment the drive fails is when it's needed most.
    /// </summary>
    /// <exception cref="IOException">It can't be read either.</exception>
    public static HistoryStore OpenToUpdate(string path)
    {
        var store = OpenForReading(path);
        if (store.NotSavedNotice is not null)
        {
            return store;
        }

        try
        {
            store.SetSetting("last_opened", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            return store;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is ReadOnly or IoError or Full or CannotOpen)
        {
            store.Dispose();
            return OpenCopy(store.DatabasePath);
        }
        catch
        {
            store.Dispose();
            throw;
        }
    }

    private static HistoryStore OpenCopy(string fullPath)
    {
        var memory = new SqliteConnection("Data Source=:memory:");
        try
        {
            memory.Open();
            if (File.Exists(fullPath))
            {
                try
                {
                    CopyTo(memory, fullPath);
                }
                catch (SqliteException)
                {
                    // Reading normally still needs a small file next to the database. "immutable" doesn't, but leaves out
                    // what was saved last, if that hasn't been moved into the main file yet.
                    CopyTo(memory, new Uri(fullPath).AbsoluteUri + "?immutable=1");
                }
            }

            var store = new HistoryStore(memory, fullPath)
            {
                NotSavedNotice = $"Nothing can be saved to {fullPath}: its drive may be full, read-only or failing, or you're not allowed to write there."
                    + " What's shown is up to date, but new information is lost when SystemTrace closes. To keep it, export it to another drive.",
            };
            store.Migrate();
            return store;
        }
        catch (SqliteException ex)
        {
            memory.Dispose();
            throw new IOException($"Can't read the history database {fullPath}: {ex.Message}", ex);
        }
        catch
        {
            memory.Dispose();
            throw;
        }
    }

    private static void CopyTo(SqliteConnection memory, string source)
    {
        using var stored = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = source, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        stored.Open();
        stored.BackupDatabase(memory);
    }

    private static HistoryStore OpenCore(string fullPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        // No pooling: the file is released as soon as the store is disposed.
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = fullPath, Pooling = false }.ToString());
        try
        {
            connection.Open();

            // SQLite quietly opens a file it may not write to as read-only, and only the first write would fail.
            if (SQLitePCL.raw.sqlite3_db_readonly(connection.Handle, "main") == 1)
            {
                throw new UnauthorizedAccessException("The file is read-only.");
            }
        }
        catch
        {
            connection.Dispose();
            throw;
        }

        var store = new HistoryStore(connection, fullPath);
        try
        {
            store.Execute("PRAGMA journal_mode = WAL;");
            store.Migrate();
            return store;
        }
        catch
        {
            store.Dispose();
            throw;
        }
    }

    public void Dispose() => _connection.Dispose();

    // ---- Events ----

    /// <summary>
    /// Adds new events. An event already stored (same channel, record ID and time) keeps its row but has its
    /// interpreted fields updated, so re-collecting with an improved interpreter also improves old history.
    /// </summary>
    /// <returns>How many events were new.</returns>
    public int ImportEvents(IEnumerable<DiagnosticEvent> events)
    {
        var before = CountEvents();
        using var transaction = _connection.BeginTransaction();
        using var command = _connection.CreateCommand();
        command.CommandText = """
            INSERT INTO events (provider, channel, event_id, record_id, timestamp_utc_ticks, offset_minutes, severity, kind,
                subject, detail, file_path, bug_check_json, power_button_pressed, message_id, data_id, imported_utc_ticks, test_json, change_json)
            VALUES ($provider, $channel, $eventId, $recordId, $ticks, $offset, $severity, $kind,
                $subject, $detail, $filePath, $bugCheck, $powerButton, $message, $data, $imported, $test, $change)
            ON CONFLICT (channel, record_id, timestamp_utc_ticks) DO UPDATE SET
                severity = excluded.severity, kind = excluded.kind, subject = excluded.subject, detail = excluded.detail,
                file_path = excluded.file_path, bug_check_json = excluded.bug_check_json,
                power_button_pressed = excluded.power_button_pressed, message_id = excluded.message_id,
                data_id = excluded.data_id, test_json = excluded.test_json, change_json = excluded.change_json
            """;

        // Created once and rebound per row. No explicit type, so each value binds as what it is (integer or text).
        var parameters = EventParameterNames.ToDictionary(name => name, name =>
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            command.Parameters.Add(parameter);
            return parameter;
        });

        using var addText = _connection.CreateCommand();
        addText.CommandText = "INSERT OR IGNORE INTO event_texts (text) VALUES ($text)";
        var newText = addText.Parameters.Add("$text", SqliteType.Text);
        using var findText = _connection.CreateCommand();
        findText.CommandText = "SELECT id FROM event_texts WHERE text = $text";
        var knownText = findText.Parameters.Add("$text", SqliteType.Text);
        var textIds = new Dictionary<string, long>(StringComparer.Ordinal);
        long TextId(string text)
        {
            if (!textIds.TryGetValue(text, out var id))
            {
                newText.Value = knownText.Value = text;
                addText.ExecuteNonQuery();
                textIds[text] = id = (long)findText.ExecuteScalar()!;
            }

            return id;
        }

        var imported = DateTimeOffset.UtcNow.UtcTicks;
        foreach (var e in events)
        {
            parameters["$provider"].Value = e.Provider;
            parameters["$channel"].Value = e.Channel;
            parameters["$eventId"].Value = e.EventId;
            parameters["$recordId"].Value = (object?)e.RecordId ?? DBNull.Value;
            parameters["$ticks"].Value = e.Timestamp.UtcTicks;
            parameters["$offset"].Value = (int)e.Timestamp.Offset.TotalMinutes;
            parameters["$severity"].Value = e.Severity.ToString();
            parameters["$kind"].Value = e.Kind.ToString();
            parameters["$subject"].Value = (object?)e.Subject ?? DBNull.Value;
            parameters["$detail"].Value = (object?)e.Detail ?? DBNull.Value;
            parameters["$filePath"].Value = (object?)e.FilePath ?? DBNull.Value;
            parameters["$bugCheck"].Value = e.BugCheck is null ? DBNull.Value : JsonSerializer.Serialize(e.BugCheck, JsonOptions);
            parameters["$powerButton"].Value = e.PowerButtonPressed ? 1 : 0;
            parameters["$message"].Value = e.Message is null ? DBNull.Value : TextId(e.Message);
            parameters["$data"].Value = TextId(JsonSerializer.Serialize(e.Data, JsonOptions));
            parameters["$imported"].Value = imported;
            parameters["$test"].Value = e.Test is null ? DBNull.Value : JsonSerializer.Serialize(e.Test, JsonOptions);
            parameters["$change"].Value = e.Change is null ? DBNull.Value : JsonSerializer.Serialize(e.Change, JsonOptions);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
        return (int)(CountEvents() - before);
    }

    /// <param name="since">Null for every stored event.</param>
    public List<DiagnosticEvent> GetEvents(DateTimeOffset? since = null) => ReadEvents("timestamp_utc_ticks >= $since", since);

    /// <summary>
    /// Every installation and update, plus the first record of each log: all that's needed to tell what is new, without
    /// reading a long history's many thousands of other events.
    /// </summary>
    public List<DiagnosticEvent> GetChangeHistory() => ReadEvents(
        """
        change_json IS NOT NULL OR (provider, channel, timestamp_utc_ticks) IN
            (SELECT provider, channel, MIN(timestamp_utc_ticks) FROM events GROUP BY provider, channel)
        """);

    private List<DiagnosticEvent> ReadEvents(string condition, DateTimeOffset? since = null)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = $"""
            SELECT provider, channel, event_id, record_id, timestamp_utc_ticks, offset_minutes, severity, kind,
                subject, detail, file_path, bug_check_json, power_button_pressed, message_id, data_id, test_json, change_json
            FROM events WHERE {condition} ORDER BY timestamp_utc_ticks
            """;
        command.Parameters.AddWithValue("$since", since?.UtcTicks ?? 0);

        // Thousands of events share a few texts, so each is read and parsed once and shared by its events.
        var texts = new Dictionary<long, string>();
        using (var textCommand = _connection.CreateCommand())
        {
            textCommand.CommandText = "SELECT id, text FROM event_texts";
            using var textReader = textCommand.ExecuteReader();
            while (textReader.Read())
            {
                texts[textReader.GetInt64(0)] = textReader.GetString(1);
            }
        }

        var parsed = new Dictionary<long, Dictionary<string, string>>();
        Dictionary<string, string> Data(long id) =>
            parsed.TryGetValue(id, out var data) ? data : parsed[id] = JsonSerializer.Deserialize<Dictionary<string, string>>(texts[id], JsonOptions) ?? [];

        var events = new List<DiagnosticEvent>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            events.Add(new DiagnosticEvent(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt32(2),
                ReadTime(reader, 4, 5),
                Enum.Parse<EventSeverity>(reader.GetString(6)),
                Enum.Parse<EventKind>(reader.GetString(7)))
            {
                RecordId = reader.IsDBNull(3) ? null : reader.GetInt64(3),
                Subject = NullableString(reader, 8),
                Detail = NullableString(reader, 9),
                FilePath = NullableString(reader, 10),
                BugCheck = NullableString(reader, 11) is { } bugCheck ? JsonSerializer.Deserialize<BugCheck>(bugCheck, JsonOptions) : null,
                PowerButtonPressed = reader.GetInt32(12) != 0,
                Message = reader.IsDBNull(13) ? null : texts[reader.GetInt64(13)],
                Data = Data(reader.GetInt64(14)),
                Test = NullableString(reader, 15) is { } test ? JsonSerializer.Deserialize<HardwareTestResult>(test, JsonOptions) : null,
                Change = NullableString(reader, 16) is { } change ? JsonSerializer.Deserialize<SystemChange>(change, JsonOptions) : null,
            });
        }

        return events;
    }

    // ---- Log coverage ----

    /// <summary>Every period the logs were collected for, oldest first per log, in this PC's time zone.</summary>
    public IReadOnlyList<LogCoverage> GetLogCoverage()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT channel, from_utc_ticks, to_utc_ticks FROM log_coverage ORDER BY channel, from_utc_ticks";
        using var reader = command.ExecuteReader();
        var result = new List<LogCoverage>();
        while (reader.Read())
        {
            result.Add(new LogCoverage(reader.GetString(0), Local(reader.GetInt64(1)), Local(reader.GetInt64(2))));
        }

        return result;

        static DateTimeOffset Local(long utcTicks) => new DateTimeOffset(utcTicks, TimeSpan.Zero).ToLocalTime();
    }

    /// <summary>
    /// Notes that a log was collected at <paramref name="collectedAt"/> when its oldest record was from <paramref name="oldest"/>.
    /// If that is after the previous collection, records in between were lost, and a new period starts.
    /// </summary>
    /// <param name="lastImport">When events were last stored: stands in for the previous collection in a history from before coverage was kept.</param>
    public void ExtendLogCoverage(string channel, DateTimeOffset oldest, DateTimeOffset collectedAt, DateTimeOffset? lastImport)
    {
        if (oldest > collectedAt)
        {
            return; // The clock was changed; this says nothing reliable.
        }

        using var transaction = _connection.BeginTransaction();
        var last = Row("SELECT id, to_utc_ticks FROM log_coverage WHERE channel = $channel ORDER BY to_utc_ticks DESC LIMIT 1");
        if (last is null && lastImport is { } import && Row("SELECT 0, MIN(timestamp_utc_ticks) FROM events WHERE channel = $channel") is { } first && first.Ticks < oldest.UtcTicks)
        {
            Run("INSERT INTO log_coverage (channel, from_utc_ticks, to_utc_ticks) VALUES ($channel, $a, $b)", first.Ticks, Math.Max(first.Ticks, import.UtcTicks));
            last = Row("SELECT id, to_utc_ticks FROM log_coverage WHERE channel = $channel");
        }

        if (last is { } previous && oldest.UtcTicks <= previous.Ticks)
        {
            Run("UPDATE log_coverage SET to_utc_ticks = MAX(to_utc_ticks, $b) WHERE id = $a", previous.Id, collectedAt.UtcTicks);
        }
        else
        {
            Run("INSERT INTO log_coverage (channel, from_utc_ticks, to_utc_ticks) VALUES ($channel, $a, $b)", oldest.UtcTicks, collectedAt.UtcTicks);
        }

        transaction.Commit();

        (long Id, long Ticks)? Row(string sql)
        {
            using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            command.Parameters.AddWithValue("$channel", channel);
            using var reader = command.ExecuteReader();
            return reader.Read() && !reader.IsDBNull(1) ? (reader.GetInt64(0), reader.GetInt64(1)) : null;
        }

        void Run(string sql, long a, long b)
        {
            using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            command.Parameters.AddWithValue("$channel", channel);
            command.Parameters.AddWithValue("$a", a);
            command.Parameters.AddWithValue("$b", b);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>When an event was last added; null for an empty history.</summary>
    public DateTimeOffset? GetLastImportTime()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT MAX(imported_utc_ticks) FROM events";
        return command.ExecuteScalar() is long ticks ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
    }

    // ---- Settings ----

    /// <summary>A stored value, e.g. the event catalog version the history was last collected with.</summary>
    public string? GetSetting(string key)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT value FROM settings WHERE key = $key";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() as string;
    }

    public void SetSetting(string key, string value)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "INSERT INTO settings (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }

    // ---- Inventory scans ----

    public SnapshotEntry SaveInventory(InventorySnapshot snapshot)
    {
        using var transaction = _connection.BeginTransaction();
        using var command = _connection.CreateCommand();
        command.CommandText = """
            INSERT INTO inventory_snapshots (taken_utc_ticks, offset_minutes, json) VALUES ($ticks, $offset, $json);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$ticks", snapshot.TakenAt.UtcTicks);
        command.Parameters.AddWithValue("$offset", (int)snapshot.TakenAt.Offset.TotalMinutes);
        command.Parameters.AddWithValue("$json", string.Empty);
        var id = (long)command.ExecuteScalar()!;
        using var update = _connection.CreateCommand();
        update.CommandText = "UPDATE inventory_snapshots SET json = $json WHERE id = $id";
        update.Parameters.AddWithValue("$json", SaveScanItems(id, snapshot));
        update.Parameters.AddWithValue("$id", id);
        update.ExecuteNonQuery();
        transaction.Commit();
        return new SnapshotEntry(id, snapshot.TakenAt);
    }

    /// <returns>What to store with the scan itself: everything except the items, which <see cref="ScanItems"/> shares between scans.</returns>
    private string SaveScanItems(long id, InventorySnapshot snapshot)
    {
        // Anything found in a category that otherwise failed stays with the scan: it's no basis for comparing later ones.
        var partial = snapshot.Items.Where(i => snapshot.Unreadable.Contains(i.Category)).ToList();
        new ScanItems(_connection, JsonOptions).Save(id, snapshot.Items.Except(partial), snapshot.Unreadable);
        return JsonSerializer.Serialize(snapshot with { Items = partial }, JsonOptions);
    }

    /// <summary>How often an item was updated (version, start setting or file) from the first scan up to this one.</summary>
    public Func<InventoryItem, int> GetUpdateCounts(long scanId)
    {
        var counts = new ScanItems(_connection, JsonOptions).UpdateCounts(scanId);
        return item => counts.GetValueOrDefault(ScanItems.Identity(item));
    }

    /// <summary>Saved scans, oldest first, without loading their contents.</summary>
    public List<SnapshotEntry> GetInventories()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT id, taken_utc_ticks, offset_minutes FROM inventory_snapshots ORDER BY taken_utc_ticks";
        using var reader = command.ExecuteReader();
        var result = new List<SnapshotEntry>();
        while (reader.Read())
        {
            result.Add(new SnapshotEntry(reader.GetInt64(0), ReadTime(reader, 1, 2)));
        }

        return result;
    }

    public InventorySnapshot? LoadInventory(long id)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT json FROM inventory_snapshots WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        if (command.ExecuteScalar() is not string json || JsonSerializer.Deserialize<InventorySnapshot>(json, JsonOptions) is not { } scan)
        {
            return null;
        }

        var items = new ScanItems(_connection, JsonOptions).Load(id).Where(i => !scan.Unreadable.Contains(i.Category));
        return scan with { Items = [.. scan.Items, .. items] };
    }

    // ---- Crash dump analyses ----

    /// <summary>Saves (or replaces) what was learned from one dump file, with the debugger's full output if it ran.</summary>
    public void SaveDumpAnalysis(DumpAnalysis analysis, string? debuggerOutput)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            INSERT INTO dump_analyses (file_name, analyzed_utc_ticks, json, debugger_output)
            VALUES ($name, $ticks, $json, $output)
            ON CONFLICT (file_name) DO UPDATE SET
                analyzed_utc_ticks = excluded.analyzed_utc_ticks, json = excluded.json, debugger_output = excluded.debugger_output
            """;
        command.Parameters.AddWithValue("$name", analysis.FileName);
        command.Parameters.AddWithValue("$ticks", analysis.AnalyzedAt.UtcTicks);
        command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(analysis, JsonOptions));
        command.Parameters.AddWithValue("$output", (object?)debuggerOutput ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    /// <summary>Every analyzed dump, newest file first.</summary>
    public List<DumpAnalysis> GetDumpAnalyses()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT json FROM dump_analyses";
        using var reader = command.ExecuteReader();
        var result = new List<DumpAnalysis>();
        while (reader.Read())
        {
            if (JsonSerializer.Deserialize<DumpAnalysis>(reader.GetString(0), JsonOptions) is { } analysis)
            {
                result.Add(analysis);
            }
        }

        return result.OrderByDescending(a => a.Modified).ToList();
    }

    /// <summary>The debugger's full "!analyze -v" output for a dump, or null if it never ran on it.</summary>
    public string? GetDebuggerOutput(string fileName)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT debugger_output FROM dump_analyses WHERE file_name = $name";
        command.Parameters.AddWithValue("$name", fileName);
        return command.ExecuteScalar() as string;
    }

    // ---- Clearing and deleting ----

    /// <summary>Removes every resolution and ignore, making all findings active again. History itself is kept.</summary>
    /// <returns>How many were removed.</returns>
    public int ClearResolutions()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "DELETE FROM resolutions";
        return command.ExecuteNonQuery();
    }

    /// <summary>
    /// Deletes a history database and its SQLite side files (-wal, -shm), then the folder if that leaves it empty and it can be removed.
    /// The database must not be open. Nothing else in the folder is touched.
    /// </summary>
    /// <returns>The files that were deleted.</returns>
    public static List<string> DeleteDatabase(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var deleted = new List<string>();
        foreach (var file in new[] { fullPath, fullPath + "-wal", fullPath + "-shm" })
        {
            if (File.Exists(file))
            {
                File.Delete(file);
                deleted.Add(file);
            }
        }

        var folder = Path.GetDirectoryName(fullPath);
        if (folder is not null && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            try
            {
                Directory.Delete(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Not allowed, or in use: the history is gone, and an empty folder is harmless.
            }
        }

        return deleted;
    }

    /// <summary>The newest stored event's time, so collection can resume from there.</summary>
    public DateTimeOffset? GetLatestEventTime()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT timestamp_utc_ticks, offset_minutes FROM events ORDER BY timestamp_utc_ticks DESC LIMIT 1";
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadTime(reader, 0, 1) : null;
    }

    public long CountEvents() => Scalar("SELECT COUNT(*) FROM events");

    public long CountEvents(DateTimeOffset before)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM events WHERE timestamp_utc_ticks < $before";
        command.Parameters.AddWithValue("$before", before.UtcTicks);
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>
    /// Deletes every event from before a time. It's remembered (<see cref="EventsKeptFrom"/>), so they aren't collected
    /// again from the Windows logs, and the graph shows that time as unknown instead of quiet.
    /// </summary>
    public void DeleteEvents(DateTimeOffset before)
    {
        using (var transaction = _connection.BeginTransaction())
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                DELETE FROM events WHERE timestamp_utc_ticks < $before;
                DELETE FROM event_texts WHERE id NOT IN (
                    SELECT data_id FROM events UNION SELECT message_id FROM events WHERE message_id IS NOT NULL);
                DELETE FROM log_coverage WHERE to_utc_ticks <= $before;
                UPDATE log_coverage SET from_utc_ticks = $before WHERE from_utc_ticks < $before;
                """;
            command.Parameters.AddWithValue("$before", before.UtcTicks);
            command.ExecuteNonQuery();
            SetSetting(EventsKeptFromSetting, before.UtcTicks.ToString(CultureInfo.InvariantCulture));
            transaction.Commit();
        }

        Shrink();
    }

    private const string EventsKeptFromSetting = "events_kept_from";

    /// <summary>Events from before this were deleted by the user; null if none ever were.</summary>
    public DateTimeOffset? EventsKeptFrom =>
        long.TryParse(GetSetting(EventsKeptFromSetting), NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;

    // ---- Configuration snapshots ----

    /// <summary>
    /// Saves the snapshot only if the configuration differs from the latest saved one, so running
    /// "config" repeatedly does not fill the history with identical copies.
    /// </summary>
    /// <returns>The new entry, or null if nothing changed.</returns>
    public SnapshotEntry? SaveSnapshotIfChanged(ConfigurationSnapshot snapshot)
    {
        // Hash the configuration without its timestamp: two identical configurations taken at different times are the same.
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(snapshot with { System = snapshot.System with { CollectedAt = default } }, JsonOptions))));

        using (var latest = _connection.CreateCommand())
        {
            latest.CommandText = "SELECT content_hash FROM snapshots ORDER BY taken_utc_ticks DESC LIMIT 1";
            if (latest.ExecuteScalar() is string previous && previous == hash)
            {
                return null;
            }
        }

        var takenAt = snapshot.System.CollectedAt;
        using var insert = _connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO snapshots (taken_utc_ticks, offset_minutes, content_hash, json) VALUES ($ticks, $offset, $hash, $json);
            SELECT last_insert_rowid();
            """;
        insert.Parameters.AddWithValue("$ticks", takenAt.UtcTicks);
        insert.Parameters.AddWithValue("$offset", (int)takenAt.Offset.TotalMinutes);
        insert.Parameters.AddWithValue("$hash", hash);
        insert.Parameters.AddWithValue("$json", JsonSerializer.Serialize(snapshot, JsonOptions));
        return new SnapshotEntry((long)insert.ExecuteScalar()!, takenAt);
    }

    public List<SnapshotEntry> GetSnapshots()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT id, taken_utc_ticks, offset_minutes FROM snapshots ORDER BY taken_utc_ticks";
        var entries = new List<SnapshotEntry>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new SnapshotEntry(reader.GetInt64(0), ReadTime(reader, 1, 2)));
        }

        return entries;
    }

    public ConfigurationSnapshot? LoadSnapshot(long id)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT json FROM snapshots WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() is string json ? JsonSerializer.Deserialize<ConfigurationSnapshot>(json, JsonOptions) : null;
    }

    // ---- Notes ----

    public UserNote AddNote(DateTimeOffset at, string text)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            INSERT INTO notes (at_utc_ticks, offset_minutes, text) VALUES ($ticks, $offset, $text);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$ticks", at.UtcTicks);
        command.Parameters.AddWithValue("$offset", (int)at.Offset.TotalMinutes);
        command.Parameters.AddWithValue("$text", text);
        return new UserNote((long)command.ExecuteScalar()!, at, text);
    }

    public List<UserNote> GetNotes()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT id, at_utc_ticks, offset_minutes, text FROM notes ORDER BY at_utc_ticks";
        var notes = new List<UserNote>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            notes.Add(new UserNote(reader.GetInt64(0), ReadTime(reader, 1, 2), reader.GetString(3)));
        }

        return notes;
    }

    // ---- Finding resolutions ----

    public void SetResolution(FindingResolution resolution)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            INSERT INTO resolutions (finding_key, resolved_utc_ticks, offset_minutes, note, kind) VALUES ($key, $ticks, $offset, $note, $kind)
            ON CONFLICT (finding_key) DO UPDATE SET resolved_utc_ticks = excluded.resolved_utc_ticks,
                offset_minutes = excluded.offset_minutes, note = excluded.note, kind = excluded.kind
            """;
        command.Parameters.AddWithValue("$key", resolution.Key);
        command.Parameters.AddWithValue("$kind", resolution.Kind.ToString());
        command.Parameters.AddWithValue("$ticks", resolution.ResolvedAt.UtcTicks);
        command.Parameters.AddWithValue("$offset", (int)resolution.ResolvedAt.Offset.TotalMinutes);
        command.Parameters.AddWithValue("$note", (object?)resolution.Note ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    /// <returns>True if the finding had been resolved.</returns>
    public bool RemoveResolution(string key)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "DELETE FROM resolutions WHERE finding_key = $key";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteNonQuery() > 0;
    }

    public Dictionary<string, FindingResolution> GetResolutions()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT finding_key, resolved_utc_ticks, offset_minutes, note, kind FROM resolutions";
        var resolutions = new Dictionary<string, FindingResolution>(StringComparer.Ordinal);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var key = reader.GetString(0);
            resolutions[key] = new FindingResolution(key, ReadTime(reader, 1, 2), NullableString(reader, 3))
            {
                Kind = Enum.Parse<ResolutionKind>(reader.GetString(4)),
            };
        }

        return resolutions;
    }

    // ---- Recordings ----

    public long StartRecordingSession(DateTimeOffset startedAt, TimeSpan interval)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            INSERT INTO recording_sessions (started_utc_ticks, offset_minutes, interval_ms) VALUES ($ticks, $offset, $interval);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$ticks", startedAt.UtcTicks);
        command.Parameters.AddWithValue("$offset", (int)startedAt.Offset.TotalMinutes);
        command.Parameters.AddWithValue("$interval", (long)interval.TotalMilliseconds);
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>Appends samples and adds them to the session's count, in one transaction.</summary>
    public void SaveSamples(long sessionId, IReadOnlyCollection<MetricSample> samples)
    {
        if (samples.Count == 0)
        {
            return;
        }

        using var transaction = _connection.BeginTransaction();
        using (var insert = _connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO samples (session_id, utc_ticks, offset_minutes, values_json) VALUES ($session, $ticks, $offset, $values)";
            var session = insert.Parameters.Add("$session", SqliteType.Integer);
            var ticks = insert.Parameters.Add("$ticks", SqliteType.Integer);
            var offset = insert.Parameters.Add("$offset", SqliteType.Integer);
            var values = insert.Parameters.Add("$values", SqliteType.Blob);
            session.Value = sessionId;
            foreach (var sample in samples)
            {
                ticks.Value = sample.Timestamp.UtcTicks;
                offset.Value = (int)sample.Timestamp.Offset.TotalMinutes;
                values.Value = PackedJson.Pack(sample.Values);
                insert.ExecuteNonQuery();
            }
        }

        using (var count = _connection.CreateCommand())
        {
            count.CommandText = "UPDATE recording_sessions SET sample_count = sample_count + $added WHERE id = $session";
            count.Parameters.AddWithValue("$added", samples.Count);
            count.Parameters.AddWithValue("$session", sessionId);
            count.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    public void FinishRecordingSession(long sessionId, DateTimeOffset stoppedAt)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "UPDATE recording_sessions SET stopped_utc_ticks = $ticks WHERE id = $session";
        command.Parameters.AddWithValue("$ticks", stoppedAt.UtcTicks);
        command.Parameters.AddWithValue("$session", sessionId);
        command.ExecuteNonQuery();
    }

    public List<RecordingSession> GetRecordingSessions()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT id, started_utc_ticks, offset_minutes, stopped_utc_ticks, interval_ms, sample_count
            FROM recording_sessions ORDER BY started_utc_ticks
            """;
        var sessions = new List<RecordingSession>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var started = ReadTime(reader, 1, 2);
            DateTimeOffset? stopped = reader.IsDBNull(3)
                ? null
                : new DateTimeOffset(reader.GetInt64(3), TimeSpan.Zero).ToOffset(started.Offset);
            sessions.Add(new RecordingSession(reader.GetInt64(0), started, stopped, TimeSpan.FromMilliseconds(reader.GetInt64(4)), reader.GetInt32(5)));
        }

        return sessions;
    }

    /// <summary>Samples in [from, to], oldest first.</summary>
    public List<MetricSample> GetSamples(DateTimeOffset from, DateTimeOffset to)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT utc_ticks, offset_minutes, values_json FROM samples
            WHERE utc_ticks BETWEEN $from AND $to ORDER BY utc_ticks
            """;
        command.Parameters.AddWithValue("$from", from.UtcTicks);
        command.Parameters.AddWithValue("$to", to.UtcTicks);
        var samples = new List<MetricSample>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            samples.Add(new MetricSample(
                ReadTime(reader, 0, 1),
                PackedJson.Read<Dictionary<string, double>>(reader, 2) ?? []));
        }

        return samples;
    }

    /// <summary>Deletes a recording with everything sampled during it. Its space is reused by later recordings.</summary>
    /// <returns>True if it existed.</returns>
    public bool DeleteRecording(long sessionId)
    {
        using var transaction = _connection.BeginTransaction();
        using var command = _connection.CreateCommand();
        command.CommandText = "DELETE FROM samples WHERE session_id = $session; DELETE FROM process_samples WHERE session_id = $session";
        command.Parameters.AddWithValue("$session", sessionId);
        command.ExecuteNonQuery();
        command.CommandText = "DELETE FROM recording_sessions WHERE id = $session";
        var existed = command.ExecuteNonQuery() > 0;
        transaction.Commit();
        return existed;
    }

    public void DeleteAllRecordings()
    {
        using (var transaction = _connection.BeginTransaction())
        {
            Execute("DELETE FROM samples; DELETE FROM process_samples; DELETE FROM recording_sessions;");
            transaction.Commit();
        }

        Shrink();
    }

    /// <summary>One recording's samples newer than a time (null for all), for following it while it runs.</summary>
    public List<MetricSample> GetSamplesAfter(long sessionId, DateTimeOffset? after)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT utc_ticks, offset_minutes, values_json FROM samples WHERE utc_ticks > $after AND session_id = $session ORDER BY utc_ticks";
        command.Parameters.AddWithValue("$after", after?.UtcTicks ?? 0);
        command.Parameters.AddWithValue("$session", sessionId);
        using var reader = command.ExecuteReader();
        var result = new List<MetricSample>();
        while (reader.Read())
        {
            result.Add(new MetricSample(ReadTime(reader, 0, 1), PackedJson.Read<Dictionary<string, double>>(reader, 2) ?? []));
        }

        return result;
    }

    /// <summary>The same for its programs.</summary>
    public List<ProcessSample> GetProcessSamplesAfter(long sessionId, DateTimeOffset? after)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT utc_ticks, offset_minutes, json FROM process_samples WHERE utc_ticks > $after AND session_id = $session ORDER BY utc_ticks";
        command.Parameters.AddWithValue("$after", after?.UtcTicks ?? 0);
        command.Parameters.AddWithValue("$session", sessionId);
        using var reader = command.ExecuteReader();
        var result = new List<ProcessSample>();
        while (reader.Read())
        {
            result.Add(new ProcessSample(ReadTime(reader, 0, 1), PackedJson.Read<List<ProcessUsage>>(reader, 2) ?? []));
        }

        return result;
    }

    public long CountSamples() => Scalar("SELECT COUNT(*) FROM samples");

    public void SaveProcessSamples(long sessionId, IReadOnlyCollection<ProcessSample> samples)
    {
        if (samples.Count == 0)
        {
            return;
        }

        using var transaction = _connection.BeginTransaction();
        using var command = _connection.CreateCommand();
        command.CommandText = "INSERT INTO process_samples (session_id, utc_ticks, offset_minutes, json) VALUES ($session, $ticks, $offset, $json)";
        var session = command.Parameters.Add("$session", SqliteType.Integer);
        var ticks = command.Parameters.Add("$ticks", SqliteType.Integer);
        var offset = command.Parameters.Add("$offset", SqliteType.Integer);
        var json = command.Parameters.Add("$json", SqliteType.Blob);
        foreach (var sample in samples)
        {
            session.Value = sessionId;
            ticks.Value = sample.Timestamp.UtcTicks;
            offset.Value = (int)sample.Timestamp.Offset.TotalMinutes;
            json.Value = PackedJson.Pack(sample.Processes);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>Process samples taken between two times (inclusive), oldest first.</summary>
    public List<ProcessSample> GetProcessSamples(DateTimeOffset from, DateTimeOffset to)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT utc_ticks, offset_minutes, json FROM process_samples WHERE utc_ticks >= $from AND utc_ticks <= $to ORDER BY utc_ticks";
        command.Parameters.AddWithValue("$from", from.UtcTicks);
        command.Parameters.AddWithValue("$to", to.UtcTicks);
        using var reader = command.ExecuteReader();
        var result = new List<ProcessSample>();
        while (reader.Read())
        {
            var processes = PackedJson.Read<List<ProcessUsage>>(reader, 2) ?? [];
            result.Add(new ProcessSample(ReadTime(reader, 0, 1), processes));
        }

        return result;
    }

    /// <summary>The session's recorded sample count as stored, or -1 if the session doesn't exist in this database.</summary>
    public int GetSessionSampleCount(long sessionId)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT sample_count FROM recording_sessions WHERE id = $session";
        command.Parameters.AddWithValue("$session", sessionId);
        return command.ExecuteScalar() is long count ? (int)count : -1;
    }

    // ---- Helpers ----

    private void Migrate()
    {
        var version = (int)Scalar("PRAGMA user_version");
        if (version > Migrations.Length)
        {
            throw new InvalidOperationException(
                $"{DatabasePath} was created by a newer SystemTrace (schema {version}); this version understands up to {Migrations.Length}.");
        }

        if (version == Migrations.Length)
        {
            return;
        }

        // Rebuilding a table drops it while others still refer to it. SQLite ignores this setting inside a transaction.
        Execute("PRAGMA foreign_keys = OFF;");
        var shrinks = version is > 0 and < LastShrinkingVersion;
        while (version < Migrations.Length)
        {
            // BeginTransaction takes the write lock, waiting for anyone else who has it. Read the version again once
            // it's held: on a first launch several connections open the new database at once, and another one may
            // have done this step while this one waited.
            using var transaction = _connection.BeginTransaction();
            version = (int)Scalar("PRAGMA user_version");
            if (version < Migrations.Length)
            {
                Execute(Migrations[version]);
                version++;
                if (version == ScanItemsVersion)
                {
                    MoveScans();
                }

                Execute(string.Create(CultureInfo.InvariantCulture, $"PRAGMA user_version = {version};"));
            }

            transaction.Commit();
        }

        Execute("PRAGMA foreign_keys = ON;");
        if (shrinks)
        {
            Shrink();
        }
    }

    // Deleting only marks space as free for later; this gives it back to the disk.
    private void Shrink()
    {
        try
        {
            Execute("VACUUM; PRAGMA wal_checkpoint(TRUNCATE);");
        }
        catch (SqliteException)
        {
            // In use by another connection, or no room for the copy it makes. The history works the same, just larger.
        }
    }

    // Needs the comparison code, so it can't be SQL like the other steps. Runs in the migration's transaction.
    private void MoveScans()
    {
        var ids = new List<long>();
        using (var command = _connection.CreateCommand())
        {
            command.CommandText = "SELECT id FROM inventory_snapshots ORDER BY id";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                ids.Add(reader.GetInt64(0));
            }
        }

        foreach (var id in ids)
        {
            using var read = _connection.CreateCommand();
            read.CommandText = "SELECT json FROM inventory_snapshots WHERE id = $id";
            read.Parameters.AddWithValue("$id", id);
            var snapshot = JsonSerializer.Deserialize<InventorySnapshot>((string)read.ExecuteScalar()!, JsonOptions)!;
            using var write = _connection.CreateCommand();
            write.CommandText = "UPDATE inventory_snapshots SET json = $json WHERE id = $id";
            write.Parameters.AddWithValue("$id", id);
            write.Parameters.AddWithValue("$json", SaveScanItems(id, snapshot));
            write.ExecuteNonQuery();
        }
    }

    private void Execute(string sql)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private long Scalar(string sql)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    // Stored as UTC ticks (sortable across time-zone and daylight-saving changes) plus the original offset.
    private static DateTimeOffset ReadTime(SqliteDataReader reader, int ticksColumn, int offsetColumn)
    {
        var offset = TimeSpan.FromMinutes(reader.GetInt32(offsetColumn));
        return new DateTimeOffset(reader.GetInt64(ticksColumn), TimeSpan.Zero).ToOffset(offset);
    }

    private static string? NullableString(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column) ? null : reader.GetString(column);
}
