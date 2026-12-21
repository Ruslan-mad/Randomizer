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

    [Fact]
    public void WeightedKindCannotStartANewDraw()
    {
        using var store = _data.Open();
        var engine = new DrawEngine(store);
        Assert.Throws<InvalidOperationException>(() => engine.ValidateStart(new(0, 0, Kind: DrawKind.Weighted,
            Entries: [new DrawEntry("A", Weight: 1)])));
    }

    [Fact]
    public void TeamNamesTrimFallbackAndUseStartSnapshot()
    {
        using var store = _data.Open();
        var engine = new DrawEngine(store, new Clock(), _ => 0);
        var entries = new[] { new DrawEntry("A"), new DrawEntry("B"), new DrawEntry("C"), new DrawEntry("D") };
        var names = new[] { "  Falcons  ", "  " };
        engine.Start(new(0, 0, Kind: DrawKind.Teams, Entries: entries, TeamCount: 2, TeamNames: names));
        entries[0] = new DrawEntry("Changed");
        names[0] = "Changed Team";
        names[1] = "Changed Team 2";
        Assert.True(engine.Stop());
        var result = engine.Snapshot.Current!;
        Assert.Equal(new[] { "Falcons", "Команда 2" }, result.Items!
            .Select(i => i.Group).Distinct().OrderBy(x => x == "Falcons" ? 0 : 1));
        Assert.DoesNotContain(result.Items!, i => i.Label == "Changed");
    }

    [Theory]
    [InlineData("same", " SAME ")]
    [InlineData("Команда 2", "")]
    [InlineData("New\nTeam", "Blue")]
    [InlineData("123456789012345678901234567890123", "Blue")]
    public void TeamNamesRejectDuplicatesNewlinesAndLongLabels(string first, string second)
    {
        using var store = _data.Open();
        var engine = new DrawEngine(store);
        Assert.Throws<ArgumentException>(() => engine.ValidateStart(new(0, 0, Kind: DrawKind.Teams,
            Entries: [new DrawEntry("A"), new DrawEntry("B")], TeamCount: 2, TeamNames: [first, second])));
    }

    [Fact]
    public void TeamNamesRequireOneNamePerTeam()
    {
        using var store = _data.Open();
        var engine = new DrawEngine(store);
        Assert.Throws<ArgumentException>(() => engine.ValidateStart(new(0, 0, Kind: DrawKind.Teams,
            Entries: [new DrawEntry("A"), new DrawEntry("B"), new DrawEntry("C")], TeamCount: 2,
            TeamNames: ["Only one"] )));
    }

    [Fact]
    public void RenameTeamsUpdatesOnlyCurrentDrawAndSurvivesRestart()
    {
        DrawResult previous;
        DrawResult renamed;
        using (var store = _data.Open())
        {
            var engine = new DrawEngine(store, new Clock(), _ => 0);
            var entries = new[] { new DrawEntry("A"), new DrawEntry("B"), new DrawEntry("C"), new DrawEntry("D") };
            previous = engine.Draw(new(0, 0, Kind: DrawKind.Teams, Entries: entries, TeamCount: 2,
                TeamNames: ["Blue", "Gold"]));
            var current = engine.Draw(new(0, 0, Kind: DrawKind.Teams, Entries: entries, TeamCount: 2,
                TeamNames: ["Red", "Green"]));
            renamed = engine.RenameCurrentTeams([" North ", "South"]);
            Assert.Equal(current.Id, renamed.Id);
            Assert.Equal(new[] { "North", "South" }, renamed.Items!.Select(i => i.Group).Distinct().OrderBy(x => x));
            Assert.Equal(new[] { "North", "South" }, engine.Snapshot.Options!.TeamNames);
            Assert.Equal(2, engine.Snapshot.Options.TeamCount);
            Assert.Equal(previous.Items!.Select(i => i.Group), engine.History().First().Items!.Select(i => i.Group));
        }

        using var reopened = _data.Open();
        var restoredEngine = new DrawEngine(reopened);
        var history = reopened.AllHistory();
        Assert.Equal(previous.Items!.Select(i => i.Group), history[0].Items!.Select(i => i.Group));
        Assert.Equal(renamed.Items!.Select(i => i.Group), history[1].Items!.Select(i => i.Group));
        Assert.Equal(new[] { "North", "South" }, restoredEngine.Snapshot.Options!.TeamNames);
        Assert.Equal(2, restoredEngine.Snapshot.Options.TeamCount);
        Assert.Equal(restoredEngine.Snapshot.Options.TeamNames,
            restoredEngine.Snapshot.Current!.Items!.Select(i => i.Group).Distinct());
    }

    [Fact]
    public void TeamRenameRejectsInvalidNamesWithoutChangingWinner()
    {
        using var store = _data.Open();
        var engine = new DrawEngine(store, new Clock(), _ => 0);
        var draw = engine.Draw(new(0, 0, Kind: DrawKind.Teams,
            Entries: [new DrawEntry("A"), new DrawEntry("B")], TeamCount: 2));
        var oldGroups = draw.Items!.Select(i => i.Group).ToArray();
        Assert.Throws<ArgumentException>(() => engine.RenameCurrentTeams(["Blue", " blue "]));
        Assert.Throws<ArgumentException>(() => engine.RenameCurrentTeams(["only one"]));
        Assert.Equal(oldGroups, engine.Snapshot.Current!.Items!.Select(i => i.Group));
    }

    [Fact]
    public void TeamRenameRequiresARevealedCurrentWinnerAndNoReplay()
    {
        using var store = _data.Open();
        var engine = new DrawEngine(store, new Clock(), _ => 0);
        engine.Start(new(0, 0, Kind: DrawKind.Teams,
            Entries: [new DrawEntry("A"), new DrawEntry("B")], TeamCount: 2));
        Assert.True(engine.Stop());
        Assert.Throws<InvalidOperationException>(() => engine.RenameCurrentTeams(["A", "B"]));
        engine.MarkRevealed();
        var id = engine.Snapshot.Current!.Id;
        Assert.True(engine.Replay(id));
        Assert.Throws<InvalidOperationException>(() => engine.RenameCurrentTeams(["A", "B"]));
        engine.EndReplay();
        Assert.Equal(new[] { "A", "B" }, engine.RenameCurrentTeams(["A", "B"]).Items!
            .Select(i => i.Group).Distinct().OrderBy(x => x));
    }

    [Fact]
    public void TeamRenameInRehearsalChangesPracticeOnly()
    {
        using var store = _data.Open();
        var engine = new DrawEngine(store, new Clock(), _ => 0);
        engine.EnterRehearsal();
        engine.Draw(new(0, 0, Kind: DrawKind.Teams, Rehearsal: true,
            Entries: [new DrawEntry("A"), new DrawEntry("B")], TeamCount: 2));
        var renamed = engine.RenameCurrentTeams(["Practice A", "Practice B"]);
        Assert.Equal(new[] { "Practice A", "Practice B" }, renamed.Items!.Select(i => i.Group).Distinct().OrderBy(x => x));
        Assert.Empty(store.AllHistory());
    }

    [Fact]
    public void LegacyWeightedResultRemainsReadableButCannotBeStarted()
    {
        Guid session = Guid.NewGuid();
        Guid drawId = Guid.NewGuid();
        using (var store = _data.Open())
        {
            store.BeginSession(session);
            var result = new DrawResult(drawId, session, DateTimeOffset.UtcNow, [], false, "Перебор",
                Kind: DrawKind.Weighted, Items: [new DrawItem("Legacy choice")]);
            store.BeginAttempt(session, drawId);
            store.Save(result);
            store.MarkRevealed(drawId);
        }

        using var reopened = _data.Open();
        var old = reopened.History(session).Single();
        Assert.Equal(DrawKind.Weighted, old.Kind);
        Assert.Equal("Legacy choice", old.Items!.Single().Label);
        var engine = new DrawEngine(reopened);
        Assert.Throws<InvalidOperationException>(() => engine.ValidateStart(new(0, 0,
            Kind: DrawKind.Weighted, Entries: [new DrawEntry("New choice")] )));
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
