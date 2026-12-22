using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Randomizer.Core;

public sealed class EventPackageSession : IAsyncDisposable
{
    private const int FormatVersion = 1;
    private const long MaximumEntryBytes = 900L * 1024 * 1024;
    private const long MaximumPackageBytes = 8L * 1024 * 1024 * 1024;
    private const int MaximumEntries = 2048;
    private static readonly string[] RequiredFiles = ["settings.json", "appearance.json", "sound.json", "draws.sqlite3"];
    private readonly string _sessionsRoot;
    private readonly SemaphoreSlim _operation = new(1, 1);
    private FileStream? _packageLease;
    private bool _disposed;

    private EventPackageSession(string sessionsRoot, string dataPath)
    {
        _sessionsRoot = sessionsRoot;
        DataPath = dataPath;
    }

    public string DataPath { get; }
    public string? PackagePath { get; private set; }

    public static Task<EventPackageSession> CreateAsync(string sessionsRoot, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            string root = Path.GetFullPath(sessionsRoot);
            Directory.CreateDirectory(root);
            EnsureSafeRoot(root);
            string data = Path.Combine(root, "session-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(data);
            return new EventPackageSession(root, data);
        }, ct);

    public static Task<EventPackageSession> OpenAsync(string path, string sessionsRoot, CancellationToken ct = default) =>
        Task.Run(() => OpenCore(path, sessionsRoot, ct), ct);

    public async Task SaveAsAsync(string path, IReadOnlyCollection<string> referenced,
        IReadOnlyDictionary<string, byte[]>? metadata = null, CancellationToken ct = default)
    {
        string[] refs = referenced?.ToArray() ?? throw new ArgumentNullException(nameof(referenced));
        var savedMetadata = CopyMetadata(metadata);
        await _operation.WaitAsync(ct);
        try { await Task.Run(() => SaveAsCore(path, refs, savedMetadata, ct), ct); }
        finally { _operation.Release(); }
    }

    public Task SaveAsAsync(string path, IReadOnlyCollection<string> referenced, CancellationToken ct) =>
        SaveAsAsync(path, referenced, metadata: null, ct);

    public async Task CheckpointAsync(IReadOnlyCollection<string> referenced,
        IReadOnlyDictionary<string, byte[]>? metadata = null, CancellationToken ct = default)
    {
        string[] refs = referenced?.ToArray() ?? throw new ArgumentNullException(nameof(referenced));
        var savedMetadata = CopyMetadata(metadata);
        await _operation.WaitAsync(ct);
        try { await Task.Run(() => CheckpointCore(refs, savedMetadata, ct), ct); }
        finally { _operation.Release(); }
    }

    public Task CheckpointAsync(IReadOnlyCollection<string> referenced, CancellationToken ct) =>
        CheckpointAsync(referenced, metadata: null, ct);

    private static EventPackageSession OpenCore(string path, string sessionsRoot, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string package = ValidatePackagePath(path);
        string root = Path.GetFullPath(sessionsRoot);
        Directory.CreateDirectory(root);
        EnsureSafeRoot(root);
        var session = new EventPackageSession(root, Path.Combine(root, "session-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(session.DataPath);
        try
        {
            session._packageLease = AcquireLease(package);
            using var db = OpenPackage(package, SqliteOpenMode.ReadOnly);
            ValidatePackage(db);
            var entries = ReadEntries(db);
            if (!RequiredFiles.All(entries.ContainsKey)) throw new InvalidDataException("В мероприятии отсутствуют обязательные файлы.");
            ValidateManifest(db, entries);
            foreach (var entry in entries.Values)
            {
                ct.ThrowIfCancellationRequested();
                string target = ResolveInside(session.DataPath, entry.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (entry.Size < 0 || entry.Size > MaximumEntryBytes) throw new InvalidDataException("Размер файла мероприятия превышает ограничение.");
                string digest;
                using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using var blob = new SqliteBlob(db, "main", "entries", "data", entry.RowId, true);
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    byte[] buffer = new byte[128 * 1024];
                    int read;
                    while ((read = blob.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        output.Write(buffer, 0, read);
                        hash.AppendData(buffer, 0, read);
                    }
                    output.Flush(true);
                    digest = Convert.ToHexString(hash.GetHashAndReset());
                }
                if (new FileInfo(target).Length != entry.Size || !string.Equals(digest, entry.Hash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Файл мероприятия повреждён.");
                File.SetLastWriteTimeUtc(target, new DateTime(entry.LastWriteTicks, DateTimeKind.Utc));
            }
            string database = Path.Combine(session.DataPath, "draws.sqlite3");
            if (!SqliteResultStore.ValidateSnapshot(database)) throw new InvalidDataException("Снимок истории повреждён.");
            foreach (string reference in SnapshotMediaReferences(database))
                if (!entries.ContainsKey(reference)) throw new InvalidDataException("В мероприятии отсутствует файл из истории.");
            foreach (string config in RequiredFiles.Take(3))
                foreach (string reference in JsonMediaReferences(Path.Combine(session.DataPath, config)))
                    if (!entries.ContainsKey(reference)) throw new InvalidDataException("В мероприятии отсутствует файл из настроек.");
            session.PackagePath = package;
            return session;
        }
        catch
        {
            session._packageLease?.Dispose();
            session.TryDeleteDirectory(session.DataPath);
            throw;
        }
    }

    private void SaveAsCore(string path, IReadOnlyCollection<string> referenced, IReadOnlyDictionary<string, byte[]>? metadata, CancellationToken ct)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string destination = ValidatePackagePath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var references = NormalizeReferences(referenced);
        if (PackagePath is not null && string.Equals(PackagePath, destination, StringComparison.OrdinalIgnoreCase))
        {
            CheckpointCore(referenced, metadata, ct);
            return;
        }
        FileStream? targetLease = AcquireLease(destination);
        string temp = Path.Combine(Path.GetDirectoryName(destination)!, "." + Path.GetFileName(destination) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            BuildPackage(temp, references, null, metadata, verifyFull: true, ct);
            if (File.Exists(destination)) File.Replace(temp, destination, null);
            else File.Move(temp, destination);
            _packageLease?.Dispose();
            _packageLease = targetLease;
            targetLease = null;
            PackagePath = destination;
        }
        finally { targetLease?.Dispose(); DeletePackageAndSidecars(temp); }
    }

    private void CheckpointCore(IReadOnlyCollection<string> referenced, IReadOnlyDictionary<string, byte[]>? metadata, CancellationToken ct)
    {
        ThrowIfDisposed();
        if (PackagePath is null || _packageLease is null) throw new InvalidOperationException("Сначала сохраните мероприятие.");
        var references = NormalizeReferences(referenced);
        string snapshot = Path.Combine(DataPath, ".draws-" + Guid.NewGuid().ToString("N") + ".sqlite3");
        try
        {
            BuildPackage(PackagePath, references, snapshot, metadata, verifyFull: false, ct);
        }
        finally { DeletePackageAndSidecars(snapshot); }
    }

    private void BuildPackage(string path, IReadOnlyCollection<string> references, string? snapshot,
        IReadOnlyDictionary<string, byte[]>? metadata, bool verifyFull, CancellationToken ct)
    {
        string snapshotPath = snapshot ?? Path.Combine(DataPath, ".draws-" + Guid.NewGuid().ToString("N") + ".sqlite3");
        bool ownsSnapshot = snapshot is null;
        string tempPackage = path;
        var metadataFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (metadata is not null)
                foreach (var (name, bytes) in metadata)
                {
                    if (!RequiredFiles.Take(3).Contains(name, StringComparer.OrdinalIgnoreCase) || bytes is null || bytes.LongLength > MaximumEntryBytes)
                        throw new InvalidDataException("Недопустимый снимок настроек мероприятия.");
                    if (metadataFiles.ContainsKey(name)) throw new InvalidDataException("Повторный файл настроек мероприятия.");
                    string staged = Path.Combine(DataPath, ".metadata-" + Guid.NewGuid().ToString("N") + ".tmp");
                    using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    { output.Write(bytes); output.Flush(true); }
                    metadataFiles.Add(name, staged);
                }
            SqliteResultStore.CreateSnapshot(Path.Combine(DataPath, "draws.sqlite3"), snapshotPath);
            var wanted = new HashSet<string>(RequiredFiles, StringComparer.OrdinalIgnoreCase);
            wanted.Add("draws.sqlite3");
            foreach (string reference in references) wanted.Add(reference);
            foreach (string reference in SnapshotMediaReferences(snapshotPath)) wanted.Add(reference);
            if (wanted.Count > MaximumEntries) throw new InvalidDataException("Слишком много файлов мероприятия.");
            foreach (string required in RequiredFiles.Where(f => f != "draws.sqlite3"))
                if (!metadataFiles.ContainsKey(required) && !File.Exists(Path.Combine(DataPath, required))) throw new FileNotFoundException("Не найден обязательный файл мероприятия.", required);
            bool existing = File.Exists(tempPackage);
            using var db = OpenPackage(tempPackage, SqliteOpenMode.ReadWriteCreate);
            if (existing) ValidatePackage(db, verifyFull: false);
            InitializePackage(db);
            using var transaction = db.BeginTransaction();
            long totalBytes = 0;
            foreach (string name in wanted.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                string source = name == "draws.sqlite3" ? snapshotPath : metadataFiles.TryGetValue(name, out string? staged) ? staged : ResolveInside(DataPath, name);
                if (!File.Exists(source)) throw new FileNotFoundException("Не найден связанный файл мероприятия.", name);
                var info = new FileInfo(source);
                if (info.Length < 0 || info.Length > MaximumEntryBytes) throw new InvalidDataException("Размер файла мероприятия превышает ограничение.");
                totalBytes = checked(totalBytes + info.Length);
                if (totalBytes > MaximumPackageBytes) throw new InvalidDataException("Общий размер мероприятия превышает ограничение.");
                if (RequiredFiles.Take(3).Contains(name, StringComparer.OrdinalIgnoreCase)) ValidateJson(source);
                bool force = name == "draws.sqlite3" || metadataFiles.ContainsKey(name);
                if (!force && ExistingMatches(db, transaction, name, info.Length, info.LastWriteTimeUtc.Ticks)) continue;
                WriteEntry(db, transaction, name, source, info, ct);
            }
            // Delete stale rows without a transient SQL list.
            var keep = wanted.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string old in ReadEntries(db, transaction).Keys)
                if (!keep.Contains(old))
                {
                    using var delete = db.CreateCommand(); delete.Transaction = transaction;
                    delete.CommandText = "DELETE FROM entries WHERE path=$path"; delete.Parameters.AddWithValue("$path", old); delete.ExecuteNonQuery();
                }
            using (var meta = db.CreateCommand())
            {
                meta.Transaction = transaction;
                meta.CommandText = "INSERT INTO package_meta(key,value) VALUES('format','Randomizer.EventPackage'),('version',$version),('manifest',$manifest) ON CONFLICT(key) DO UPDATE SET value=excluded.value";
                meta.Parameters.AddWithValue("$version", FormatVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
                meta.Parameters.AddWithValue("$manifest", JsonSerializer.Serialize(wanted.OrderBy(name => name, StringComparer.OrdinalIgnoreCase)));
                meta.ExecuteNonQuery();
            }
            if (verifyFull)
            {
                using var check = db.CreateCommand(); check.CommandText = "PRAGMA integrity_check";
                check.Transaction = transaction;
                if (!string.Equals(check.ExecuteScalar() as string, "ok", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Проверка мероприятия не пройдена.");
            }
            var saved = ReadEntries(db, transaction);
            if (saved.Count != wanted.Count || wanted.Any(name => !saved.ContainsKey(name))) throw new InvalidDataException("Состав мероприятия не совпал с манифестом.");
            ValidateManifest(db, saved, transaction);
            transaction.Commit();
        }
        finally
        {
            if (ownsSnapshot) DeletePackageAndSidecars(snapshotPath);
            foreach (string staged in metadataFiles.Values) DeletePackageAndSidecars(staged);
        }
    }

    private static void InitializePackage(SqliteConnection db)
    {
        using var command = db.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL; CREATE TABLE IF NOT EXISTS package_meta(key TEXT PRIMARY KEY,value TEXT NOT NULL); CREATE TABLE IF NOT EXISTS entries(path TEXT PRIMARY KEY COLLATE NOCASE,size INTEGER NOT NULL,last_write_ticks INTEGER NOT NULL,sha256 TEXT NOT NULL,data BLOB NOT NULL);";
        command.ExecuteNonQuery();
    }

    private static bool ExistingMatches(SqliteConnection db, SqliteTransaction transaction, string path, long size, long ticks)
    {
        using var command = db.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT size,last_write_ticks FROM entries WHERE path=$path"; command.Parameters.AddWithValue("$path", path);
        using var reader = command.ExecuteReader();
        return reader.Read() && reader.GetInt64(0) == size && reader.GetInt64(1) == ticks;
    }

    private static void WriteEntry(SqliteConnection db, SqliteTransaction transaction, string name, string source, FileInfo info, CancellationToken ct)
    {
        long row;
        using (var insert = db.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO entries(path,size,last_write_ticks,sha256,data) VALUES($path,$size,$ticks,'',zeroblob($size)) ON CONFLICT(path) DO UPDATE SET size=excluded.size,last_write_ticks=excluded.last_write_ticks,sha256='',data=zeroblob(excluded.size) RETURNING rowid";
            insert.Parameters.AddWithValue("$path", name); insert.Parameters.AddWithValue("$size", info.Length); insert.Parameters.AddWithValue("$ticks", info.LastWriteTimeUtc.Ticks);
            row = (long)insert.ExecuteScalar()!;
        }
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.SequentialScan);
        using var blob = new SqliteBlob(db, "main", "entries", "data", row, false);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024]; int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested(); blob.Write(buffer, 0, read); hash.AppendData(buffer, 0, read);
        }
        if (input.Length != info.Length) throw new IOException("Файл изменился во время упаковки.");
        string digest = Convert.ToHexString(hash.GetHashAndReset());
        using var update = db.CreateCommand(); update.Transaction = transaction;
        update.CommandText = "UPDATE entries SET sha256=$hash WHERE rowid=$row"; update.Parameters.AddWithValue("$hash", digest); update.Parameters.AddWithValue("$row", row); update.ExecuteNonQuery();
    }

    private sealed record Entry(string Path, long RowId, long Size, long LastWriteTicks, string Hash);

    private static Dictionary<string, Entry> ReadEntries(SqliteConnection db, SqliteTransaction? transaction = null)
    {
        using var command = db.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT path,rowid,size,last_write_ticks,sha256 FROM entries";
        using var reader = command.ExecuteReader(); var entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            string path = reader.GetString(0); ValidateRelative(path);
            if (!entries.TryAdd(path, new(path, reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetString(4)))) throw new InvalidDataException("В мероприятии повторяется путь.");
            var entry = entries[path];
            if (entry.Size < 0 || entry.Size > MaximumEntryBytes || entry.Hash.Length != 64 || !entry.Hash.All(Uri.IsHexDigit))
                throw new InvalidDataException("Метаданные файла мероприятия повреждены.");
            if (entries.Count > MaximumEntries) throw new InvalidDataException("Слишком много файлов мероприятия.");
        }
        return entries;
    }

    private static IReadOnlyList<string> SnapshotMediaReferences(string databasePath)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = Path.GetFullPath(databasePath), Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand(); command.CommandText = "SELECT items FROM draws WHERE items IS NOT NULL";
        using var reader = command.ExecuteReader(); var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            DrawItem[]? items;
            try { items = JsonSerializer.Deserialize<DrawItem[]>(reader.GetString(0)); }
            catch (JsonException ex) { throw new InvalidDataException("История содержит повреждённые ссылки на медиа.", ex); }
            foreach (string? image in items?.Select(item => item.ImagePath).Where(image => !string.IsNullOrWhiteSpace(image)) ?? [])
            {
                string path = image!.Replace('\\', '/');
                ValidateRelative(path);
                if (path.Split('/')[0] is not ("Photos" or "Media" or "Audio")) throw new InvalidDataException("В истории есть ссылка на файл вне мероприятия.");
                result.Add(path);
            }
        }
        return result.ToArray();
    }

    private static IReadOnlyList<string> JsonMediaReferences(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Visit(document.RootElement);
        return result.ToArray();

        void Visit(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.String)
            {
                string? value = element.GetString()?.Replace('\\', '/');
                if (value is not null && (value.StartsWith("Media/", StringComparison.Ordinal) || value.StartsWith("Photos/", StringComparison.Ordinal) || value.StartsWith("Audio/", StringComparison.Ordinal)))
                {
                    ValidateRelative(value);
                    result.Add(value);
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in element.EnumerateArray()) Visit(child);
            }
            else if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in element.EnumerateObject()) Visit(property.Value);
            }
        }
    }

    private static void ValidatePackage(SqliteConnection db, bool verifyFull = true)
    {
        using var check = db.CreateCommand();
        if (verifyFull)
        {
            check.CommandText = "PRAGMA integrity_check";
            if (!string.Equals(check.ExecuteScalar() as string, "ok", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Файл мероприятия повреждён.");
        }
        check.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'";
        if ((long)check.ExecuteScalar()! != 2) throw new InvalidDataException("Неизвестный формат мероприятия.");
        check.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type IN ('trigger','view') AND name NOT LIKE 'sqlite_%'";
        if ((long)check.ExecuteScalar()! != 0) throw new InvalidDataException("Недопустимый объект в мероприятии.");
        check.CommandText = "SELECT value FROM package_meta WHERE key='format'";
        if (!Equals(check.ExecuteScalar(), "Randomizer.EventPackage")) throw new InvalidDataException("Неизвестный формат мероприятия.");
        check.CommandText = "SELECT value FROM package_meta WHERE key='version'";
        if (!Equals(check.ExecuteScalar(), FormatVersion.ToString(System.Globalization.CultureInfo.InvariantCulture))) throw new InvalidDataException("Версия мероприятия не поддерживается.");
        var entries = ReadEntries(db);
        ValidateManifest(db, entries);
    }

    private static void ValidateManifest(SqliteConnection db, IReadOnlyDictionary<string, Entry> entries, SqliteTransaction? transaction = null)
    {
        using var command = db.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT value FROM package_meta WHERE key='manifest'";
        string? value = command.ExecuteScalar() as string;
        if (value is null) throw new InvalidDataException("В мероприятии отсутствует список файлов.");
        string[] paths;
        try { paths = JsonSerializer.Deserialize<string[]>(value) ?? throw new InvalidDataException("Список файлов мероприятия повреждён."); }
        catch (JsonException ex) { throw new InvalidDataException("Список файлов мероприятия повреждён.", ex); }
        var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            ValidateRelative(path);
            if (!expected.Add(path)) throw new InvalidDataException("В списке файлов мероприятия есть повтор.");
        }
        if (expected.Count != entries.Count || entries.Keys.Any(path => !expected.Contains(path)) || !RequiredFiles.All(expected.Contains))
            throw new InvalidDataException("Состав файлов мероприятия не совпадает со списком.");
    }

    private static void ValidateJson(string path)
    {
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("Файл настроек слишком велик.");
        try { using var json = JsonDocument.Parse(File.ReadAllBytes(path)); }
        catch (JsonException ex) { throw new InvalidDataException("Файл настроек мероприятия повреждён.", ex); }
    }

    private static SqliteConnection OpenPackage(string path, SqliteOpenMode mode)
    {
        SQLitePCL.Batteries_V2.Init();
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false, DefaultTimeout = 2 }.ToString());
        db.Open(); return db;
    }

    private static FileStream AcquireLease(string package) => new(package + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);

    private static string[] NormalizeReferences(IReadOnlyCollection<string> referenced)
    {
        ArgumentNullException.ThrowIfNull(referenced); var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string item in referenced)
        {
            if (item is null) throw new InvalidDataException("Недопустимая ссылка на файл.");
            string path = item.Replace('\\', '/'); ValidateRelative(path);
            string top = path.Split('/')[0];
            if (top is not ("Media" or "Photos" or "Audio")) throw new InvalidDataException("Ссылка выходит за список файлов мероприятия.");
            if (!result.Add(path)) throw new InvalidDataException("В списке есть повторный путь.");
        }
        return result.ToArray();
    }

    private static void ValidateRelative(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.Contains(':') || path.StartsWith('/') || path.Contains('\\')) throw new InvalidDataException("Недопустимый путь в мероприятии.");
        string[] parts = path.Split('/');
        if (parts.Any(p => string.IsNullOrWhiteSpace(p) || p is "." or "..")) throw new InvalidDataException("Недопустимый путь в мероприятии.");
        if (RequiredFiles.Contains(path, StringComparer.OrdinalIgnoreCase) && !RequiredFiles.Contains(path, StringComparer.Ordinal)) throw new InvalidDataException("Недопустимое имя файла мероприятия.");
        if (!RequiredFiles.Contains(path, StringComparer.Ordinal) && parts[0] is not ("Media" or "Photos" or "Audio")) throw new InvalidDataException("Недопустимый файл мероприятия.");
    }

    private static string ResolveInside(string root, string relative)
    {
        ValidateRelative(relative); string basePath = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        if ((File.GetAttributes(Path.GetFullPath(root)) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Папка мероприятия использует внешнюю ссылку.");
        string full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(basePath, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Путь выходит за папку мероприятия.");
        string current = Path.GetFullPath(root);
        foreach (string part in relative.Split('/'))
        {
            current = Path.Combine(current, part);
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Ссылки на внешние файлы запрещены.");
        }
        return full;
    }

    private static void DeletePackageAndSidecars(string path)
    {
        foreach (string suffix in new[] { "", "-journal", "-wal", "-shm" }) try { File.Delete(path + suffix); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private void TryDeleteDirectory(string path)
    {
        string full = Path.GetFullPath(path);
        string root = Path.GetFullPath(_sessionsRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(full).StartsWith("session-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(Path.GetFileName(full)[8..], "N", out _)) return;
        try { EnsureSafeRoot(Path.GetDirectoryName(full)!); if (ContainsReparsePoint(full)) return; }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }
        for (int attempt = 0; attempt < 8; attempt++)
        {
            try { Directory.Delete(full, true); return; }
            catch (IOException) { Thread.Sleep(125); }
            catch (UnauthorizedAccessException) { Thread.Sleep(125); }
        }
    }

    private static bool ContainsReparsePoint(string path)
    {
        if (!Directory.Exists(path)) return false;
        foreach (string child in Directory.EnumerateFileSystemEntries(path))
        {
            if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) return true;
            if (Directory.Exists(child) && ContainsReparsePoint(child)) return true;
        }
        return false;
    }

    private async Task TryDeleteDirectoryAsync(string path)
    {
        string full = Path.GetFullPath(path);
        string root = Path.GetFullPath(_sessionsRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(full).StartsWith("session-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(Path.GetFileName(full)[8..], "N", out _)) return;
        try { EnsureSafeRoot(Path.GetDirectoryName(full)!); if (ContainsReparsePoint(full)) return; }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }
        for (int attempt = 0; attempt < 8; attempt++)
        {
            try { Directory.Delete(full, true); return; }
            catch (IOException) { await Task.Delay(125); }
            catch (UnauthorizedAccessException) { await Task.Delay(125); }
        }
    }

    private static string ValidatePackagePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string full = Path.GetFullPath(path);
        if (!string.Equals(Path.GetExtension(full), ".randomizer", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Файл мероприятия должен иметь расширение .randomizer.");
        return full;
    }

    private static IReadOnlyDictionary<string, byte[]>? CopyMetadata(IReadOnlyDictionary<string, byte[]>? metadata)
    {
        if (metadata is null) return null;
        var copy = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, bytes) in metadata)
            if (string.IsNullOrWhiteSpace(name) || bytes is null || !copy.TryAdd(name, bytes.ToArray()))
                throw new InvalidDataException("Недопустимый снимок настроек мероприятия.");
        return copy;
    }

    private static void EnsureSafeRoot(string root)
    {
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Папка временных сессий использует внешнюю ссылку.");
    }
    private void ThrowIfDisposed() { if (_disposed) throw new ObjectDisposedException(nameof(EventPackageSession)); }

    public async ValueTask DisposeAsync()
    {
        await _operation.WaitAsync();
        try
        {
            if (_disposed) return;
            _disposed = true; _packageLease?.Dispose(); _packageLease = null;
            await TryDeleteDirectoryAsync(DataPath);
        }
        finally { _operation.Release(); }
    }
}
