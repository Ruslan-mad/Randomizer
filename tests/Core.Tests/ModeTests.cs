using Microsoft.Data.Sqlite;
using Randomizer.Core;
using Xunit;

namespace Core.Tests;

public sealed class ModeTests : IDisposable
{
    private readonly TestData _data = new();
    public void Dispose() => _data.Dispose();

    [Fact]
    public void RestoresOldSchemaBackupAndPreservesItsDraw()
    {
        var session = Guid.NewGuid();
        var draw = Guid.NewGuid();
        CreateV1Database(_data.FileName, session, draw);
        File.Copy(_data.FileName, _data.Backup);
        File.WriteAllText(_data.FileName, "broken main database");

        using var store = _data.Open(_ => true);
        Assert.Equal(draw, store.AllHistory().Single().Id);
        Assert.Equal(17, store.AllHistory().Single().Numbers.Single());
    }

    [Theory]
    [InlineData("not-json")]
    [InlineData("[null]")]
    public void DamagedItemsInHistoryAreRecoveredWithoutNullReference(string items)
    {
        Guid drawId;
        using (var store = _data.Open())
        {
            var engine = new DrawEngine(store, new Clock(), _ => 0);
            drawId = engine.Draw(new(0, 0, Kind: DrawKind.Names,
                Entries: [new DrawEntry("Name")])).Id;
        }

        TestData.Execute(_data.Folder, $"UPDATE draws SET items='{items}' WHERE id='{drawId}'");
        using var repaired = _data.Open(_ => true);
        Assert.Equal("Name", repaired.AllHistory().Single().Items!.Single().Label);
    }

    [Fact]
    public void PrizeNoRepeatExcludesPrizeAcrossParticipantsAndKindsStayIndependent()
    {
        using var store = _data.Open();
        var engine = new DrawEngine(store, new Clock(), _ => 0);
        var prizes = new[] { new DrawEntry("Книга"), new DrawEntry("Кружка") };
        engine.Draw(new(0, 0, Kind: DrawKind.Prizes, Entries: prizes, Participant: "Аня", NoRepeats: true));
        engine.Draw(new(0, 0, Kind: DrawKind.Prizes, Entries: prizes, Participant: "Борис", NoRepeats: true));
        Assert.Throws<InvalidOperationException>(() => engine.ValidateStart(
            new(0, 0, Kind: DrawKind.Prizes, Entries: prizes, Participant: "Вера", NoRepeats: true)));

        var name = new DrawEntry("Один");
        engine.Draw(new(0, 0, Kind: DrawKind.Names, Entries: [name]));
        Assert.Equal("Один", engine.Draw(new(0, 0, Kind: DrawKind.Tickets, Entries: [name], NoRepeats: true)).Items!.Single().Label);
    }

    [Fact]
    public void TeamsRepeatEvenWhenNoRepeatsIsEnabled()
    {
        using var store = _data.Open();
        var engine = new DrawEngine(store, new Clock(), _ => 0);
        var entries = new[] { new DrawEntry("A"), new DrawEntry("B"), new DrawEntry("C") };
        var first = engine.Draw(new(0, 0, Kind: DrawKind.Teams, Entries: entries, TeamCount: 2, NoRepeats: true));
        var next = engine.Draw(new(0, 0, Kind: DrawKind.Teams, Entries: entries, TeamCount: 2, NoRepeats: true));
        Assert.Equal(3, first.Items!.Count);
        Assert.Equal(3, next.Items!.Count);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1, 1)]
    [InlineData(1, -1)]
    [InlineData(int.MaxValue, 1)]
    public void WeightedModeRejectsNonPositiveOrOverflowingWeights(int first, int second)
    {
        using var store = _data.Open();
        var engine = new DrawEngine(store);
        Assert.Throws<ArgumentException>(() => engine.ValidateStart(new(0, 0, Kind: DrawKind.Weighted,
            Entries: [new DrawEntry("A", Weight: first), new DrawEntry("B", Weight: second)])));
    }

    [Fact]
    public void DuplicateLabelsAndPhotoPathsAreRejected()
    {
        using var store = _data.Open();
        var engine = new DrawEngine(store);
        Assert.Throws<ArgumentException>(() => engine.ValidateStart(new(0, 0, Kind: DrawKind.Names,
            Entries: [new DrawEntry("  Same "), new DrawEntry("same")])));
        Assert.Throws<ArgumentException>(() => engine.ValidateStart(new(0, 0, Kind: DrawKind.Photos,
            Entries: [new DrawEntry("one", "p/a.jpg"), new DrawEntry("two", "p/a.jpg")])));
    }

    [Fact]
    public void StartingCopiesEntriesAndRehearsalDoesNotWriteLiveHistory()
    {
        using var store = _data.Open();
        var engine = new DrawEngine(store, new Clock(), _ => 0);
        engine.EnterRehearsal();
        var entries = new[] { new DrawEntry("Before"), new DrawEntry("Other") };
        engine.Start(new(0, 0, Kind: DrawKind.Names, Entries: entries, Rehearsal: true));
        entries[0] = new DrawEntry("After");
        entries[1] = new DrawEntry("After too");
        Assert.True(engine.Stop());
        Assert.Equal("Before", engine.Snapshot.Current!.Items!.Single().Label);
        Assert.Empty(store.AllHistory());
    }

    private static void CreateV1Database(string path, Guid session, Guid draw)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE sessions(id TEXT PRIMARY KEY, created TEXT NOT NULL, active INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE draws(id TEXT PRIMARY KEY, session TEXT NOT NULL REFERENCES sessions(id),
                created TEXT NOT NULL, nums TEXT NOT NULL, rehearsal INTEGER NOT NULL CHECK(rehearsal=0),
                animation TEXT NOT NULL, revealed INTEGER NOT NULL DEFAULT 0, from_no INTEGER NOT NULL,
                to_no INTEGER NOT NULL, digits INTEGER NOT NULL, duration_ms INTEGER NOT NULL,
                draw_number INTEGER NOT NULL);
            CREATE TABLE attempts(session TEXT PRIMARY KEY REFERENCES sessions(id), id TEXT NOT NULL UNIQUE);
            INSERT INTO sessions VALUES($s, '2026-01-01T00:00:00.0000000+00:00', 1);
            INSERT INTO draws VALUES($d, $s, '2026-01-01T00:00:00.0000000+00:00', '17', 0,
                'Перебор', 1, 17, 17, 2, 0, 1);
            """;
        command.Parameters.AddWithValue("$s", session.ToString());
        command.Parameters.AddWithValue("$d", draw.ToString());
        command.ExecuteNonQuery();
    }
}
