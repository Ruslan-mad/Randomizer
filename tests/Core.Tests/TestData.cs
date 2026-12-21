using Microsoft.Data.Sqlite;
using Randomizer.Core;
using Xunit;

namespace Core.Tests;

public sealed class TestData : IDisposable
{
    public string Folder { get; } = Directory.CreateTempSubdirectory("Randomizer-Core-").FullName;
    public string FileName => Path.Combine(Folder, "draws.sqlite3");
    public string Backup => FileName + ".bak";
    public SqliteResultStore Open(Func<string, bool>? prompt = null) => new(Folder, prompt);

    public static SqliteConnection Connect(string folder)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(folder, "draws.sqlite3"),
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString());
        connection.Open();
        return connection;
    }

    public static void Execute(string folder, string sql)
    {
        using var db = Connect(folder);
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public void Dispose() => Directory.Delete(Folder, recursive: true);
}

internal sealed class Clock : TimeProvider
{
    private long _ticks;
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
    public override DateTimeOffset GetUtcNow() => Now;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => _ticks;
    public void Advance(TimeSpan span) => _ticks += span.Ticks;
}

internal static class EngineTestExtensions
{
    public static DrawResult Draw(this DrawEngine engine, DrawOptions options)
    {
        engine.Start(options);
        Assert.True(engine.Stop(), engine.Snapshot.Error);
        engine.MarkRevealed();
        return engine.Snapshot.Current!;
    }
}
