using Microsoft.Data.Sqlite;
using Randomizer.Core;
using Xunit;

namespace Core.Tests;

public sealed class StorageTests : IDisposable
{
    internal const string BlockInsert = """
        CREATE TRIGGER reject_draw BEFORE INSERT ON draws
        BEGIN SELECT RAISE(ROLLBACK,'simulated disk failure'); END
        """;
    private readonly TestData _data = new();
    public void Dispose() => _data.Dispose();

    [Fact]
    public void RollbackHidesWinnerAndRetryPreservesTheAttempt()
    {
        using var db = _data.Open();
        int calls = 0;
        var engine = new DrawEngine(db, new Clock(), _ => { calls++; return 0; });
        engine.Start(new(41, 43));
        using var probe = TestData.Connect(_data.Folder);
        using var read = probe.CreateCommand();
        read.CommandText = "SELECT id FROM attempts";
        var id = Guid.Parse((string)read.ExecuteScalar()!);
        TestData.Execute(_data.Folder, BlockInsert);
        Assert.False(engine.Stop());
        Assert.False(engine.Stop());
        Assert.False(engine.RetrySave());
        Assert.Null(engine.Snapshot.Current);
        Assert.Equal(DrawPhase.SaveFailed, engine.Snapshot.Phase);
        Assert.True(db.Interrupted);
        Assert.Empty(engine.History());
        Assert.Throws<InvalidOperationException>(() => engine.NewSession());
        Assert.Throws<InvalidOperationException>(() => engine.Start(new(0, 1)));
        Assert.Throws<InvalidOperationException>(() => engine.Replay(id));
        TestData.Execute(_data.Folder, "DROP TRIGGER reject_draw");
        Assert.True(engine.RetrySave(), engine.Snapshot.Error);
        Assert.False(engine.RetrySave());
        Assert.Equal(1, calls);
        Assert.False(db.Interrupted);
        var result = engine.Snapshot.Current!;
        Assert.Equal(id, result.Id);
        Assert.Equal(41, result.Numbers.Single());
        db.Save(result);
        Assert.Throws<InvalidOperationException>(() => db.Save(result with { Numbers = [42] }));
        Assert.Single(engine.History());
        Assert.Equal(41, engine.History().Single().Numbers.Single());
    }

    [Fact]
    public void NewSessionReplayAndPurgeProtectActivePool()
    {
        using var db = _data.Open();
        int calls = 0;
        var engine = new DrawEngine(db, new Clock(), _ => { calls++; return 0; });
        var original = engine.Draw(new(1, 1, NoRepeats: true));
        Assert.NotEqual(original.SessionId, engine.NewSession());
        Assert.Empty(engine.History());
        var live = engine.Draw(new(1, 1, NoRepeats: true));
        Assert.Equal(1, live.DrawNumber);
        Assert.True(engine.Replay(original.Id));
        Assert.Equal(original.Id, engine.Snapshot.Current!.Id);
        engine.EndReplay();
        Assert.Equal(live.Id, engine.Snapshot.Current!.Id);
        Assert.Equal(2, engine.AllHistory().Count);
        Assert.Equal(2, calls);
        engine.DeleteCompletedSessions();
        Assert.Equal(live.Id, engine.AllHistory().Single().Id);
        Assert.Throws<InvalidOperationException>(() => engine.Start(new(1, 1, NoRepeats: true)));
        engine.EndSession();
        Assert.Null(db.ActiveSessionId);
    }

    [Fact]
    public void RestartPreservesMetadataOrderAndUnrevealedState()
    {
        DrawResult saved;
        using (var store = _data.Open())
        {
            var clock = new Clock();
            var engine = new DrawEngine(store, clock);
            engine.Draw(new(1, 2));
            clock.Now -= TimeSpan.FromDays(2);
            engine.Start(new(5, 9, 3, Digits: 6, Animation: "По разрядам"));
            clock.Advance(TimeSpan.FromSeconds(22));
            Assert.True(engine.Stop());
            saved = engine.Snapshot.Current!;
        }
        using var reopened = _data.Open();
        var restored = new DrawEngine(reopened);
        var actual = restored.Snapshot.Current!;
        Assert.Equal(saved with { Numbers = actual.Numbers }, actual);
        Assert.Equal(saved.Numbers, actual.Numbers);
        Assert.Equal(2, actual.DrawNumber);
        Assert.False(actual.Revealed);
        Assert.False(restored.Interrupted);
        restored.MarkRevealed();
        Assert.True(restored.History().Last().Revealed);
    }

    [Fact]
    public void RecoveryRequiresConsentAndPreservesOriginalAndJournal()
    {
        DrawResult original;
        using (var store = _data.Open())
        {
            var engine = new DrawEngine(store);
            original = engine.Draw(new(22, 22));
        }
        File.WriteAllText(_data.FileName, "damaged database");
        File.WriteAllText(_data.FileName + "-wal", "old journal");
        Assert.Throws<InvalidDataException>(() => _data.Open(_ => false));
        Assert.Equal("damaged database", File.ReadAllText(_data.FileName));
        Assert.Equal("old journal", File.ReadAllText(_data.FileName + "-wal"));
        using var db = _data.Open(message => message.Contains("Восстановить"));
        var result = db.AllHistory().Single();
        Assert.Equal(original.Id, result.Id);
        Assert.True(result.Revealed);
        var preserved = Directory.GetFiles(_data.Folder, "*.corrupt-*").Single(p => !p.EndsWith("-wal"));
        Assert.Equal("damaged database", File.ReadAllText(preserved));
        Assert.Equal("old journal", File.ReadAllText(preserved + "-wal"));
    }

    [Fact]
    public void LogicalDamageWithValidSqlitePagesCanBeRecovered()
    {
        using (var store = _data.Open())
        {
            var engine = new DrawEngine(store);
            engine.Draw(new(12, 12));
        }
        TestData.Execute(_data.Folder, "UPDATE draws SET nums='12,12'");
        using var repaired = _data.Open(prompt => prompt.Contains("номерами"));
        Assert.Equal(12, repaired.AllHistory().Single().Numbers.Single());
    }

    [Fact]
    public void DamagedBackupCannotReplaceOriginal()
    {
        using (_data.Open()) { }
        File.WriteAllText(_data.FileName, "bad main");
        File.WriteAllText(_data.Backup, "bad backup");
        Assert.Throws<InvalidDataException>(() => _data.Open(_ => true));
        Assert.Equal("bad main", File.ReadAllText(_data.FileName));
        Assert.Equal("bad backup", File.ReadAllText(_data.Backup));
    }

    [Fact]
    public void PublishedBackupContainsEachCommittedStepWithoutSidecars()
    {
        using var store = _data.Open();
        var engine = new DrawEngine(store);
        void CheckCopy(long attempts, long draws, long revealed)
        {
            Assert.Null(store.BackupWarning);
            Assert.Empty(Directory.GetFiles(_data.Folder, "*.tmp*"));
            string snapshot = Path.Combine(_data.Folder, "isolated-copy.sqlite3");
            File.Copy(_data.Backup, snapshot, overwrite: true);
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = snapshot, Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ToString());
            db.Open();
            using var query = db.CreateCommand();
            query.CommandText = "PRAGMA journal_mode";
            Assert.Equal("delete", query.ExecuteScalar());
            query.CommandText = "PRAGMA quick_check";
            Assert.Equal("ok", query.ExecuteScalar());
            query.CommandText = "SELECT (SELECT count(*) FROM attempts), count(*), coalesce(sum(revealed),0) FROM draws";
            using var result = query.ExecuteReader();
            Assert.True(result.Read());
            Assert.Equal((attempts, draws, revealed), (result.GetInt64(0), result.GetInt64(1), result.GetInt64(2)));
        }
        engine.Start(new(1, 1));
        CheckCopy(1, 0, 0);
        Assert.True(engine.Stop());
        CheckCopy(0, 1, 0);
        engine.MarkRevealed();
        CheckCopy(0, 1, 1);
    }

    [Fact]
    public void BackupFailureDoesNotInvalidateCommittedState()
    {
        using var store = _data.Open();
        var engine = new DrawEngine(store);
        File.Delete(_data.Backup);
        Directory.CreateDirectory(_data.Backup);
        var session = engine.NewSession();
        Assert.Equal(session, store.ActiveSessionId);
        engine.Draw(new(10, 10));
        Assert.True(engine.History().Single().Revealed);
        Assert.NotNull(store.BackupWarning);
        Directory.Delete(_data.Backup);
        engine.EndSession();
        Assert.Null(store.ActiveSessionId);
        Assert.Null(store.BackupWarning);
        Assert.True(File.Exists(_data.Backup));
    }

    [Fact]
    public void LockDoesNotTriggerRestoreOrModifyHistory()
    {
        using var db = _data.Open();
        var engine = new DrawEngine(db);
        var result = engine.Draw(new(11, 11));
        bool prompt = false;
        Assert.Throws<IOException>(() => _data.Open(_ => prompt = true));
        Assert.False(prompt);
        using var other = TestData.Connect(_data.Folder);
        using var transaction = other.BeginTransaction();
        Assert.Throws<SqliteException>(() => engine.ValidateStart(new(0, 1)));
        transaction.Rollback();
        Assert.False(db.Interrupted);
        Assert.Empty(Directory.GetFiles(_data.Folder, "*.corrupt-*"));
        Assert.Equal(result.Id, engine.History().Single().Id);
    }

    [Fact]
    public void InaccessiblePathNeverCreatesASession()
    {
        var path = Path.Combine(_data.Folder, "Data");
        File.WriteAllText(path, "occupied");
        Assert.ThrowsAny<IOException>(() => new SqliteResultStore(path));
        Assert.Equal("occupied", File.ReadAllText(path));
    }

    [Fact]
    public void OpensAndMigratesVersionOneSchemaWithoutLosingHistory()
    {
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _data.FileName,
            Pooling = false
        }.ToString()))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            var sid = Guid.NewGuid();
            cmd.CommandText = """
                CREATE TABLE sessions(id TEXT PRIMARY KEY, created TEXT NOT NULL, active INTEGER NOT NULL DEFAULT 0);
                CREATE TABLE draws(id TEXT PRIMARY KEY, session TEXT NOT NULL REFERENCES sessions(id), created TEXT NOT NULL,
                  nums TEXT NOT NULL, rehearsal INTEGER NOT NULL CHECK(rehearsal=0), animation TEXT NOT NULL,
                  revealed INTEGER NOT NULL DEFAULT 0, from_no INTEGER NOT NULL, to_no INTEGER NOT NULL,
                  digits INTEGER NOT NULL, duration_ms INTEGER NOT NULL, draw_number INTEGER NOT NULL);
                CREATE TABLE attempts(session TEXT PRIMARY KEY REFERENCES sessions(id), id TEXT NOT NULL UNIQUE);
                """;
            cmd.ExecuteNonQuery();
            cmd.CommandText = "INSERT INTO sessions VALUES($s,$time,1)";
            cmd.Parameters.AddWithValue("$s", sid.ToString());
            cmd.Parameters.AddWithValue("$time", DateTimeOffset.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
            cmd.CommandText = "INSERT INTO draws VALUES($id,$s,$time,'7',0,'Перебор',1,7,7,1,0,1)";
            cmd.Parameters.AddWithValue("$id", Guid.NewGuid().ToString());
            cmd.ExecuteNonQuery();
        }
        using var store = _data.Open();
        Assert.Equal(7, store.History(store.ActiveSessionId!.Value).Single().Numbers.Single());
        Assert.Equal(DrawKind.Numbers, store.AllHistory().Single().Kind);
    }

    [Fact]
    public void NonNumberKindsSurviveCloseAndReopenIncludingTicketTextAndPhotoPath()
    {
        using (var store = _data.Open())
        {
            var engine = new DrawEngine(store, new Clock(), _ => 0);
            engine.Draw(new(0, 0, Kind: DrawKind.Tickets, Entries: [new("А-0007"), new("Билет") ]));
            engine.Draw(new(0, 0, Kind: DrawKind.Photos, Entries: [new("Фото", "photos/local.jpg")]));
        }
        using var reopened = _data.Open();
        Assert.Equal("А-0007", reopened.AllHistory()[0].Items!.Single().Label);
        Assert.Equal("photos/local.jpg", reopened.AllHistory()[1].Items!.Single().ImagePath);
    }
}
