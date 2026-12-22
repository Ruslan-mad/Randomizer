using Microsoft.Data.Sqlite;

namespace Randomizer.Core;

public sealed partial class SqliteResultStore
{
    private static readonly string[] Sidecars = ["-wal", "-shm", "-journal"];

    public string? BackupWarning { get; private set; }

    public static void CreateSnapshot(string sourceDatabasePath, string destinationPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDatabasePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        string source = Path.GetFullPath(sourceDatabasePath);
        string destination = Path.GetFullPath(destinationPath);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Снимок не может перезаписать исходную базу.", nameof(destinationPath));
        using var original = Open(source, SqliteOpenMode.ReadOnly);
        using (var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        using (var snapshot = Open(destination, SqliteOpenMode.ReadWriteCreate))
        {
            using var setup = snapshot.CreateCommand();
            setup.CommandText = "PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL;";
            setup.ExecuteNonQuery();
            original.BackupDatabase(snapshot);
            CheckDatabase(snapshot, checkRows: true);
        }
        using var completed = new FileStream(destination, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        completed.Flush(flushToDisk: true);
    }

    internal static bool ValidateSnapshot(string databasePath)
    {
        try
        {
            using var db = Open(Path.GetFullPath(databasePath), SqliteOpenMode.ReadOnly);
            CheckDatabase(db, checkRows: true);
            using var command = db.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'";
            if ((long)command.ExecuteScalar()! != 3) return false;
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type IN ('trigger','view') AND name NOT LIKE 'sqlite_%'";
            return (long)command.ExecuteScalar()! == 0;
        }
        catch (Exception ex) when (IsDamaged(ex) || ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void CheckDatabase(SqliteConnection db, bool checkRows = false)
    {
        using var check = db.CreateCommand();
        check.CommandText = "PRAGMA quick_check";
        if (!string.Equals(check.ExecuteScalar() as string, "ok", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Проверка целостности истории не прошла.");
        check.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('sessions','draws')";
        if ((long)check.ExecuteScalar()! != 2)
            throw new InvalidDataException("В базе отсутствуют таблицы истории.");
        if (!checkRows) return;
        check.CommandText = "SELECT id FROM sessions WHERE active=1";
        using (var sessions = check.ExecuteReader())
        {
            if (sessions.Read()) _ = Guid.Parse(sessions.GetString(0));
            if (sessions.Read()) throw new InvalidDataException("В истории несколько активных сессий.");
        }
        check.CommandText = """
            SELECT EXISTS(SELECT 1 FROM draws d LEFT JOIN sessions s ON d.session=s.id
                WHERE s.id IS NULL OR d.rehearsal<>0 OR d.revealed NOT IN (0,1))
            """;
        if ((long)check.ExecuteScalar()! != 0)
            throw new InvalidDataException("Неверное состояние тиража или ссылка на сессию.");
        foreach (var draw in Read(db, null))
        {
            if (!Enum.IsDefined(draw.Kind))
                throw new InvalidDataException("В истории указан неизвестный вид тиража.");
            if (draw.DrawNumber < 1 || draw.Digits is < 1 or > 9 || draw.Duration < TimeSpan.Zero)
                throw new InvalidDataException("В истории есть тираж с недопустимыми параметрами.");
            if (draw.Kind == DrawKind.Numbers &&
                (draw.From < 0 || draw.To > 999_999_999 || draw.Numbers.Count is < 1 or > 100 ||
                 draw.Numbers.Any(n => n < draw.From || n > draw.To) ||
                 draw.Numbers.Distinct().Count() != draw.Numbers.Count))
                throw new InvalidDataException("В истории есть тираж с недопустимыми параметрами или номерами.");
            if (draw.Kind != DrawKind.Numbers &&
                (draw.Items is not { Count: >= 1 and <= 100 } ||
                 draw.Items.Any(i => i == null || string.IsNullOrWhiteSpace(i.Label) || i.Label.Length > 80)))
                throw new InvalidDataException("В истории есть тираж с недопустимыми элементами.");
        }
    }

    private void Backup()
    {
        // Отказ копирования после COMMIT не отменяет основную запись.
        string temp = _path + $".{Guid.NewGuid():N}.tmp";
        bool created = false;
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite))
            {
                created = true;
                using (var copy = Open(temp, SqliteOpenMode.ReadWrite))
                {
                    using var journal = copy.CreateCommand();
                    // До публикации копию можно отбросить целиком. Основное соединение остаётся WAL/FULL.
                    journal.CommandText = "PRAGMA journal_mode=MEMORY; PRAGMA synchronous=OFF;";
                    journal.ExecuteNonQuery();
                    _db.BackupDatabase(copy);
                    journal.CommandText = "PRAGMA journal_mode=DELETE";
                    if (!string.Equals(journal.ExecuteScalar() as string, "delete", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Не удалось создать автономную резервную копию истории.");
                    CheckDatabase(copy);
                }
                // SQLite закрыла снимок. Перед заменой прежней .bak записываем весь файл на диск.
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, _path + ".bak", true);
            BackupWarning = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException)
        {
            BackupWarning = $"Не удалось обновить резервную копию истории. {ex.Message}";
        }
        finally
        {
            if (created) RemoveTemporary(temp);
        }
    }

    private static void RemoveTemporary(string path)
    {
        foreach (var suffix in Sidecars.Prepend(""))
        {
            try { File.Delete(path + suffix); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private void RecoverIfNeeded(Func<string, bool>? confirm)
    {
        string backup = _path + ".bak";
        if (!File.Exists(_path) && !File.Exists(backup) && !Sidecars.Any(s => File.Exists(_path + s))) return;

        string probe = _path + $".{Guid.NewGuid():N}.probe";
        try
        {
            try
            {
                if (!File.Exists(_path)) throw new InvalidDataException("Файл истории отсутствует.");
                // Проверяем снимок. SQLite может автоматически применить журнал при открытии.
                File.Copy(_path, probe);
                foreach (string suffix in new[] { "-wal", "-journal" })
                {
                    if (File.Exists(_path + suffix)) File.Copy(_path + suffix, probe + suffix);
                }
                using var db = Open(probe, SqliteOpenMode.ReadWrite);
                CheckDatabase(db, checkRows: true);
                return;
            }
            catch (Exception ex) when (IsDamaged(ex))
            {
                if (!File.Exists(backup))
                    throw new InvalidDataException("История повреждена. Резервной копии нет. Исходные файлы сохранены.", ex);
                RemoveTemporary(probe);
                File.Copy(backup, probe);
                try
                {
                    using var copy = Open(probe, SqliteOpenMode.ReadWrite);
                    CheckDatabase(copy, checkRows: true);
                }
                catch (Exception backupError) when (IsDamaged(backupError))
                {
                    throw new InvalidDataException("История и резервная копия повреждены. Исходные файлы сохранены.", backupError);
                }

                string message = $"Невозможно прочитать историю. {ex.Message}\nВосстановить проверенную резервную копию от " +
                    $"{File.GetLastWriteTime(backup):dd.MM.yyyy HH:mm:ss}? Исходные файлы останутся в Data.";
                if (confirm?.Invoke(message) != true)
                    throw new InvalidDataException("История не восстановлена. Исходные файлы сохранены.", ex);

                // Сначала сохраняем весь исходный комплект. Не смешиваем старый WAL с новой базой.
                string preserved = _path + $".corrupt-{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}";
                foreach (string suffix in Sidecars.Prepend(""))
                {
                    if (File.Exists(_path + suffix)) File.Copy(_path + suffix, preserved + suffix);
                }
                foreach (string suffix in Sidecars) File.Delete(_path + suffix);
                File.Move(probe, _path, true);
            }
        }
        finally
        {
            RemoveTemporary(probe);
        }
    }

    // SQLITE_BUSY, SQLITE_LOCKED, ошибки доступа и ввода-вывода не означают повреждение.
    private static bool IsDamaged(Exception ex) =>
        ex is InvalidDataException or FormatException or OverflowException or
            SqliteException { SqliteErrorCode: 11 or 26 };
}
