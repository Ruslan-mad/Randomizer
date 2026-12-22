using System.Globalization;
using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Randomizer.Core;

public sealed partial class SqliteResultStore : IResultStore, IDisposable
{
    private readonly FileStream _lease;
    private readonly SqliteConnection _db;
    private readonly string _path;

    public event Action? Persisted;

    public SqliteResultStore(string dataDirectory, Func<string, bool>? confirmRecovery = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        SQLitePCL.Batteries_V2.Init();
        string root = Path.GetFullPath(dataDirectory);
        Directory.CreateDirectory(root);
        _path = Path.Combine(root, "draws.sqlite3");
        try
        {
            _lease = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException ex)
        {
            throw new IOException("История занята. Закройте второй экземпляр программы и проверьте доступ к Data.", ex);
        }

        try
        {
            RecoverIfNeeded(confirmRecovery);
            _db = Open(_path, SqliteOpenMode.ReadWriteCreate);
            try
            {
                using var setup = _db.CreateCommand();
                setup.CommandText = """
                    PRAGMA foreign_keys=ON;
                    PRAGMA journal_mode=WAL;
                    PRAGMA synchronous=FULL;
                    BEGIN IMMEDIATE;
                    CREATE TABLE IF NOT EXISTS sessions(
                        id TEXT PRIMARY KEY, created TEXT NOT NULL, active INTEGER NOT NULL DEFAULT 0);
                    CREATE UNIQUE INDEX IF NOT EXISTS one_active ON sessions(active) WHERE active=1;
                    CREATE TABLE IF NOT EXISTS draws(
                        id TEXT PRIMARY KEY, session TEXT NOT NULL REFERENCES sessions(id),
                        created TEXT NOT NULL, nums TEXT NOT NULL, rehearsal INTEGER NOT NULL CHECK(rehearsal=0),
                        animation TEXT NOT NULL, revealed INTEGER NOT NULL DEFAULT 0,
                        from_no INTEGER NOT NULL, to_no INTEGER NOT NULL, digits INTEGER NOT NULL,
                        duration_ms INTEGER NOT NULL, draw_number INTEGER NOT NULL,
                        kind INTEGER NOT NULL DEFAULT 0, items TEXT NULL);
                    CREATE UNIQUE INDEX IF NOT EXISTS draw_sequence ON draws(session,draw_number);
                    CREATE TABLE IF NOT EXISTS attempts(
                        session TEXT PRIMARY KEY REFERENCES sessions(id), id TEXT NOT NULL UNIQUE);
                    COMMIT;
                    """;
                setup.ExecuteNonQuery();
                EnsureColumn("draws", "kind", "INTEGER NOT NULL DEFAULT 0");
                EnsureColumn("draws", "items", "TEXT NULL");
                CheckDatabase(_db);
                Backup();
            }
            catch
            {
                _db.Dispose();
                throw;
            }
        }
        catch
        {
            _lease.Dispose();
            throw;
        }
    }

    private void EnsureColumn(string table, string column, string declaration)
    {
        using var command = _db.CreateCommand();
        command.CommandText = $"PRAGMA table_info({table})";
        using var reader = command.ExecuteReader();
        while (reader.Read()) if (reader.GetString(1) == column) return;
        reader.Close();
        using var alter = _db.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {declaration}";
        alter.ExecuteNonQuery();
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false,
            DefaultTimeout = 1
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        _db.Dispose();
        _lease.Dispose();
    }

    public void CheckWritable()
    {
        if (!File.Exists(_path))
            throw new IOException("Нет доступа к файлу истории. Проверьте папку Data.");
        using var probe = new FileStream(_path + $".{Guid.NewGuid():N}.tmp", FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        probe.WriteByte(1);
        probe.Flush(true);
        using var transaction = _db.BeginTransaction();
        transaction.Rollback();
    }

    public Guid? ActiveSessionId
    {
        get
        {
            using var command = _db.CreateCommand();
            command.CommandText = "SELECT id FROM sessions WHERE active=1";
            return command.ExecuteScalar() is string id ? Guid.Parse(id) : null;
        }
    }

    public bool Interrupted
    {
        get
        {
            using var command = _db.CreateCommand();
            command.CommandText = "SELECT EXISTS(SELECT 1 FROM attempts JOIN sessions ON sessions.id=attempts.session WHERE active=1)";
            return (long)command.ExecuteScalar()! != 0;
        }
    }

    private void Write(string sql, params (string Key, object Value)[] values)
    {
        using var transaction = _db.BeginTransaction();
        using var command = _db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (key, value) in values) command.Parameters.AddWithValue(key, value);
        command.ExecuteNonQuery();
        transaction.Commit();
        Backup();
        NotifyPersisted();
    }

    public void BeginSession(Guid sessionId) => Write("""
        DELETE FROM attempts;
        UPDATE sessions SET active=0 WHERE active=1;
        INSERT INTO sessions(id,created,active) VALUES($s,$time,1);
        """, ("$s", sessionId.ToString()), ("$time", DateTimeOffset.UtcNow.ToString("O")));

    public void EndSession(Guid sessionId) => Write("""
        DELETE FROM attempts WHERE session=$s;
        UPDATE sessions SET active=0 WHERE id=$s;
        """, ("$s", sessionId.ToString()));

    public void DeleteCompletedSessions(Guid activeSessionId) => Write("""
        DELETE FROM draws WHERE session IN (SELECT id FROM sessions WHERE active=0 AND id<>$s);
        DELETE FROM sessions WHERE active=0 AND id<>$s;
        """, ("$s", activeSessionId.ToString()));

    public void BeginAttempt(Guid sessionId, Guid drawId)
    {
        if (ActiveSessionId != sessionId)
            throw new InvalidOperationException("Начните новую сессию.");
        Write("""
            INSERT INTO attempts(session,id) VALUES($s,$id)
            ON CONFLICT(session) DO UPDATE SET id=excluded.id;
            """, ("$s", sessionId.ToString()), ("$id", drawId.ToString()));
    }

    public void CancelAttempt(Guid drawId) =>
        Write("DELETE FROM attempts WHERE id=$id", ("$id", drawId.ToString()));

    public void MarkRevealed(Guid drawId) =>
        Write("UPDATE draws SET revealed=1 WHERE id=$id", ("$id", drawId.ToString()));

    public void RenameTeams(Guid drawId, Guid sessionId, IReadOnlyList<DrawItem> items)
    {
        string json = JsonSerializer.Serialize(items);
        using var transaction = _db.BeginTransaction();
        using var command = _db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE draws SET items=$items
            WHERE id=$id AND session=$session AND kind=$kind AND rehearsal=0 AND revealed=1
            """;
        command.Parameters.AddWithValue("$items", json);
        command.Parameters.AddWithValue("$id", drawId.ToString());
        command.Parameters.AddWithValue("$session", sessionId.ToString());
        command.Parameters.AddWithValue("$kind", (int)DrawKind.Teams);
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Не удалось обновить названия команд текущего тиража.");

        command.CommandText = """
            SELECT COUNT(*) FROM draws
            WHERE id=$id AND session=$session AND kind=$kind AND items=$items AND revealed=1
            """;
        if ((long)command.ExecuteScalar()! != 1)
            throw new InvalidOperationException("Названия команд не совпали с записанным результатом.");

        transaction.Commit();
        Backup();
        NotifyPersisted();
    }

    public void Save(DrawResult result)
    {
        if (result.Rehearsal) throw new InvalidOperationException("Репетицию нельзя сохранять в историю.");
        using var transaction = _db.BeginTransaction();
        using var command = _db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO draws(id,session,created,nums,rehearsal,animation,revealed,from_no,to_no,digits,duration_ms,draw_number,kind,items)
            SELECT $id,$s,$time,$nums,0,$animation,0,$from,$to,$digits,$duration,$number,$kind,$items
            FROM attempts JOIN sessions ON attempts.session=sessions.id
            WHERE attempts.id=$id AND attempts.session=$s AND active=1
            ON CONFLICT(id) DO NOTHING;
            """;
        command.Parameters.AddWithValue("$id", result.Id.ToString());
        command.Parameters.AddWithValue("$s", result.SessionId.ToString());
        command.Parameters.AddWithValue("$time", result.CreatedAt.ToString("O"));
        command.Parameters.AddWithValue("$nums", string.Join(',', result.Numbers));
        command.Parameters.AddWithValue("$animation", result.Animation);
        command.Parameters.AddWithValue("$from", result.From);
        command.Parameters.AddWithValue("$to", result.To);
        command.Parameters.AddWithValue("$digits", result.Digits);
        command.Parameters.AddWithValue("$duration", (result.Duration ?? TimeSpan.Zero).Ticks / TimeSpan.TicksPerMillisecond);
        command.Parameters.AddWithValue("$number", result.DrawNumber);
        command.Parameters.AddWithValue("$kind", (int)result.Kind);
        command.Parameters.AddWithValue("$items", (object?) (result.Items == null ? null : JsonSerializer.Serialize(result.Items)) ?? DBNull.Value);
        command.ExecuteNonQuery();

        // После обрыва связи во время COMMIT этот ID уже может быть записан.
        command.CommandText = """
            SELECT COUNT(*) FROM draws WHERE id=$id AND session=$s AND created=$time
            AND nums=$nums AND rehearsal=0 AND animation=$animation AND from_no=$from
            AND to_no=$to AND digits=$digits AND duration_ms=$duration AND draw_number=$number AND kind=$kind AND items IS $items
            """;
        if ((long)command.ExecuteScalar()! != 1)
            throw new InvalidOperationException("Не совпадают данные тиража. Сохранение прервано.");
        command.CommandText = "DELETE FROM attempts WHERE id=$id AND session=$s";
        command.ExecuteNonQuery();
        transaction.Commit();
        Backup();
        NotifyPersisted();
    }

    private void NotifyPersisted()
    {
        foreach (Action handler in Persisted?.GetInvocationList().Cast<Action>() ?? [])
            try { handler(); } catch { }
    }

    public IReadOnlyList<DrawResult> History(Guid sessionId) => Read(_db, sessionId);
    public IReadOnlyList<DrawResult> AllHistory() => Read(_db, null);

    private static IReadOnlyList<DrawResult> Read(SqliteConnection db, Guid? sessionId)
    {
        using var schema = db.CreateCommand();
        schema.CommandText = "PRAGMA table_info(draws)";
        using var columnsReader = schema.ExecuteReader();
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (columnsReader.Read()) columns.Add(columnsReader.GetString(1));
        string kindColumn = columns.Contains("kind") ? "kind" : "0";
        string itemsColumn = columns.Contains("items") ? "items" : "NULL";
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT id, session, created, nums, animation, from_no, to_no, digits, duration_ms, draw_number, revealed,
            """ + kindColumn + "," + itemsColumn + " FROM draws WHERE rehearsal=0" +
            (sessionId.HasValue ? " AND session=$s ORDER BY draw_number" : " ORDER BY rowid");
        if (sessionId.HasValue) command.Parameters.AddWithValue("$s", sessionId.Value.ToString());
        using var reader = command.ExecuteReader();
        var rows = new List<DrawResult>();
        while (reader.Read())
        {
            DrawItem[]? items;
            try { items = reader.IsDBNull(12) ? null : JsonSerializer.Deserialize<DrawItem[]>(reader.GetString(12)); }
            catch (JsonException ex) { throw new InvalidDataException("В истории повреждён список элементов.", ex); }
            rows.Add(new(Guid.Parse(reader.GetString(0)), Guid.Parse(reader.GetString(1)),
                DateTimeOffset.ParseExact(reader.GetString(2), "O", CultureInfo.InvariantCulture),
                Array.AsReadOnly(string.IsNullOrEmpty(reader.GetString(3)) ? Array.Empty<int>() : reader.GetString(3).Split(',').Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray()),
                false, reader.GetString(4), reader.GetInt32(5), reader.GetInt32(6), reader.GetInt32(7),
                TimeSpan.FromMilliseconds(reader.GetInt64(8)), reader.GetInt32(9), reader.GetBoolean(10),
                reader.IsDBNull(11) ? DrawKind.Numbers : (DrawKind)reader.GetInt32(11),
                items));
        }
        return rows;
    }
}
