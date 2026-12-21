using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Randomizer.Core;

public sealed partial class SqliteResultStore : IResultStore, IDisposable
{
    private readonly FileStream _lease;
    private readonly SqliteConnection _db;
    private readonly string _path;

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
                        duration_ms INTEGER NOT NULL, draw_number INTEGER NOT NULL);
                    CREATE UNIQUE INDEX IF NOT EXISTS draw_sequence ON draws(session,draw_number);
                    CREATE TABLE IF NOT EXISTS attempts(
                        session TEXT PRIMARY KEY REFERENCES sessions(id), id TEXT NOT NULL UNIQUE);
                    COMMIT;
                    """;
                setup.ExecuteNonQuery();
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

    public void Save(DrawResult result)
    {
        if (result.Rehearsal) throw new InvalidOperationException("Репетицию нельзя сохранять в историю.");
        using var transaction = _db.BeginTransaction();
        using var command = _db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO draws(id,session,created,nums,rehearsal,animation,revealed,from_no,to_no,digits,duration_ms,draw_number)
            SELECT $id,$s,$time,$nums,0,$animation,0,$from,$to,$digits,$duration,$number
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
        command.ExecuteNonQuery();

        // После обрыва связи во время COMMIT этот ID уже может быть записан.
        command.CommandText = """
            SELECT COUNT(*) FROM draws WHERE id=$id AND session=$s AND created=$time
            AND nums=$nums AND rehearsal=0 AND animation=$animation AND from_no=$from
            AND to_no=$to AND digits=$digits AND duration_ms=$duration AND draw_number=$number
            """;
        if ((long)command.ExecuteScalar()! != 1)
            throw new InvalidOperationException("Не совпадают данные тиража. Сохранение прервано.");
        command.CommandText = "DELETE FROM attempts WHERE id=$id AND session=$s";
        command.ExecuteNonQuery();
        transaction.Commit();
        Backup();
    }

    public IReadOnlyList<DrawResult> History(Guid sessionId) => Read(_db, sessionId);
    public IReadOnlyList<DrawResult> AllHistory() => Read(_db, null);

    private static IReadOnlyList<DrawResult> Read(SqliteConnection db, Guid? sessionId)
    {
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT id, session, created, nums, animation, from_no, to_no, digits, duration_ms, draw_number, revealed
            FROM draws WHERE rehearsal=0
            """ + (sessionId.HasValue ? " AND session=$s ORDER BY draw_number" : " ORDER BY rowid");
        if (sessionId.HasValue) command.Parameters.AddWithValue("$s", sessionId.Value.ToString());
        using var reader = command.ExecuteReader();
        var rows = new List<DrawResult>();
        while (reader.Read())
        {
            rows.Add(new(Guid.Parse(reader.GetString(0)), Guid.Parse(reader.GetString(1)),
                DateTimeOffset.ParseExact(reader.GetString(2), "O", CultureInfo.InvariantCulture),
                Array.AsReadOnly(reader.GetString(3).Split(',').Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray()),
                false, reader.GetString(4), reader.GetInt32(5), reader.GetInt32(6), reader.GetInt32(7),
                TimeSpan.FromMilliseconds(reader.GetInt64(8)), reader.GetInt32(9), reader.GetBoolean(10)));
        }
        return rows;
    }
}
