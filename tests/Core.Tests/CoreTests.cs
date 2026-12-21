using Randomizer.Core;
using Xunit;

namespace Core.Tests;

public sealed class CoreTests : IDisposable
{
    private readonly TestData _data = new();
    public void Dispose() => _data.Dispose();

    [Fact]
    public void BoundsAndFormattingPreserveEveryDigit()
    {
        using var db = _data.Open();
        var engine = new DrawEngine(db);
        var all = engine.Draw(new(0, 99, Count: 100));
        Assert.Equal(Enumerable.Range(0, 100), all.Numbers.Order());
        Assert.Equal("042", all.Format(42));
        var last = engine.Draw(new(999_999_999, 999_999_999, Digits: 1));
        Assert.Equal("999999999", last.Format(last.Numbers.Single()));
        var sparse = engine.Draw(new(0, 999_999_999, 100, true));
        Assert.Equal(100, sparse.Numbers.Distinct().Count());
        Assert.All(sparse.Numbers, n => Assert.InRange(n, 100, 999_999_998));
    }

    [Theory]
    [InlineData(-1, 0, 1, 1)]
    [InlineData(0, 1000000000, 1, 1)]
    [InlineData(4, 3, 1, 1)]
    [InlineData(0, 1, 0, 1)]
    [InlineData(0, 1000, 101, 1)]
    [InlineData(0, 1, 1, 0)]
    [InlineData(0, 1, 1, 10)]
    public void RejectsInvalidInputBeforeCountdown(int from, int to, int count, int digits)
    {
        using var db = _data.Open();
        var engine = new DrawEngine(db);
        Assert.Throws<ArgumentException>(() => engine.ValidateStart(new(from, to, count, Digits: digits)));
        Assert.Throws<ArgumentException>(() => engine.Start(new(from, to, count, Digits: digits)));
        Assert.False(db.Interrupted);
        Assert.Empty(engine.History());
    }

    [Fact]
    public void ExcludesAllPastValuesRegardlessOfRangeFormatOrPreviousRule()
    {
        using var db = _data.Open();
        var engine = new DrawEngine(db);
        engine.Draw(new(42, 42));
        engine.Draw(new(42, 42, Digits: 1));
        engine.Draw(new(100, 101, 2));
        var draw = engine.Draw(new(41, 43, 2, NoRepeats: true, Digits: 5));
        Assert.Equal(new[] { 41, 43 }, draw.Numbers.Order());
        var error = Assert.Throws<InvalidOperationException>(() => engine.ValidateStart(new(41, 43, NoRepeats: true)));
        Assert.Contains("Пул пуст", error.Message);
        Assert.Throws<InvalidOperationException>(() => engine.Start(new(41, 44, 2, NoRepeats: true)));
        Assert.False(db.Interrupted);
        Assert.Equal(44, engine.Draw(new(41, 44, NoRepeats: true)).Numbers.Single());
    }

    [Fact]
    public void EveryPermutationIsReachableOnceUsingUniformRanks()
    {
        var previous = new DrawResult(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UnixEpoch,
            new[] { 1, 2, 4, 7 }, false, "Перебор");
        var pool = new NumberPool(new(1, 7, 3, true), [previous]);
        var permutations = new HashSet<string>();
        for (int first = 0; first < 3; first++)
        {
            for (int second = 0; second < 2; second++)
            {
                var ranks = new Queue<int>([first, second, 0]);
                var values = pool.Sample(3, _ => ranks.Dequeue());
                Assert.Equal(new[] { 3, 5, 6 }, values.Order());
                Assert.True(permutations.Add(string.Join(",", values)));
            }
        }
        Assert.Equal(6, permutations.Count);
    }

    [Fact]
    public async Task TimerAndButtonAcceptExactlyOneStop()
    {
        using var db = _data.Open();
        var clock = new Clock();
        int calls = 0;
        var engine = new DrawEngine(db, clock, max => { calls++; return max - 1; });
        engine.Start(new(1, 10, Mode: DrawMode.Timed, Duration: TimeSpan.FromSeconds(8)));
        Assert.Null(engine.Snapshot.Current);
        Assert.Equal(0, calls);
        clock.Now += TimeSpan.FromDays(7);
        Assert.False(engine.Tick());
        clock.Advance(TimeSpan.FromSeconds(8));
        var results = await Task.WhenAll(Task.Run(engine.Tick), Task.Run(engine.Stop), Task.Run(engine.Stop));
        Assert.Single(results, stopped => stopped);
        Assert.Equal(1, calls);
        Assert.Single(engine.History());
        Assert.False(engine.Tick());
    }

    [Fact]
    public void ManualAndEarlyTimedStopIgnoreAnimationAndUseRealElapsedTime()
    {
        using var db = _data.Open();
        var clock = new Clock();
        var engine = new DrawEngine(db, clock, n => n - 1);
        engine.Start(new(1, 10, 3, Animation: "Барабаны"));
        clock.Advance(TimeSpan.FromHours(4));
        Assert.False(engine.Tick());
        Assert.True(engine.Stop());
        var first = engine.Snapshot.Current!;
        engine.MarkRevealed();
        engine.Start(new(1, 10, 3, Mode: DrawMode.Timed, Duration: TimeSpan.FromSeconds(8)));
        clock.Advance(TimeSpan.FromMilliseconds(850));
        Assert.False(engine.Tick());
        Assert.True(engine.Stop());
        Assert.Equal(new[] { 10, 9, 8 }, first.Numbers);
        Assert.Equal(first.Numbers, engine.Snapshot.Current!.Numbers);
        Assert.Equal(TimeSpan.FromMilliseconds(850), engine.History().Last().Duration);
        Assert.Equal(TimeSpan.FromHours(4), engine.History().First().Duration);
    }

    [Fact]
    public void CancelAndValidationNeverGenerateResults()
    {
        using var db = _data.Open();
        var engine = new DrawEngine(db, new Clock(), _ => throw new Exception("Unexpected selection"));
        engine.ValidateStart(new(0, 1));
        Assert.False(db.Interrupted);
        engine.Start(new(0, 1));
        Assert.True(db.Interrupted);
        Assert.Throws<InvalidOperationException>(() => engine.EnterRehearsal());
        Assert.Throws<InvalidOperationException>(() => engine.NewSession());
        Assert.True(engine.Cancel());
        Assert.False(engine.Stop());
        Assert.Empty(engine.History());
        Assert.False(db.Interrupted);
    }

    [Fact]
    public void RehearsalUsesItsOwnPoolAndReturnsToLiveWinner()
    {
        using var db = _data.Open();
        var engine = new DrawEngine(db);
        var live = engine.Draw(new(42, 42));
        int[] manual = [42, 43];
        Assert.Throws<InvalidOperationException>(() => engine.Start(new(42, 43, 2, ManualNumbers: manual)));
        Assert.Throws<InvalidOperationException>(() => engine.Start(new(42, 43, 2, Rehearsal: true)));
        engine.EnterRehearsal();
        var options = new DrawOptions(42, 44, 2, NoRepeats: true, Rehearsal: true, ManualNumbers: manual);
        Assert.Throws<ArgumentException>(() => engine.ValidateStart(options with { ManualNumbers = [42, 42] }));
        engine.Start(options);
        manual[1] = 44;
        Assert.Throws<InvalidOperationException>(() => engine.ExitRehearsal());
        Assert.True(engine.Stop());
        Assert.Throws<InvalidOperationException>(() => engine.ExitRehearsal());
        engine.MarkRevealed();
        Assert.Equal(new[] { 42, 43 }, engine.Snapshot.Current!.Numbers);
        Assert.Throws<ArgumentException>(() => engine.Start(options with { Count = 1, ManualNumbers = [42] }));
        Assert.Equal(44, engine.Draw(new(42, 44, 1, true, Rehearsal: true)).Numbers.Single());
        Assert.False(engine.Replay(live.Id));
        engine.ExitRehearsal();
        Assert.Equal(live.Id, engine.Snapshot.Current!.Id);
        Assert.Single(engine.AllHistory());
        Assert.Equal(43, engine.Draw(new(42, 43, NoRepeats: true)).Numbers.Single());
    }
}
