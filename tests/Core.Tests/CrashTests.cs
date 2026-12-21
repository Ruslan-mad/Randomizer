using System.Diagnostics;
using Randomizer.Core;
using Xunit;

namespace Core.Tests;

// Дочерний процесс теста завершает работу без Dispose и без штатного закрытия SQLite.
internal static class CrashProbe
{
    public static int Main(string[] args)
    {
        if (args is not ["--crash-probe", var folder, var stage] ||
            !Path.GetFileName(folder).StartsWith("Randomizer-Core-") || !File.Exists(Path.Combine(folder, "draws.sqlite3")))
            return 2;

        using var store = new SqliteResultStore(folder);
        var engine = new DrawEngine(store);
        var options = new DrawOptions(81, 81, NoRepeats: true);
        engine.ValidateStart(options);
        if (stage != "validated") engine.Start(options);
        if (stage == "failed")
        {
            TestData.Execute(folder, StorageTests.BlockInsert);
            if (engine.Stop() || engine.Snapshot.Phase != DrawPhase.SaveFailed) return 3;
        }
        if (stage == "committed" && !engine.Stop()) return 4;
        Console.WriteLine($"ready-{stage}");
        Console.Out.Flush();
        Process.GetCurrentProcess().Kill();
        return 5;
    }
}

public sealed class CrashTests
{
    [Theory]
    [InlineData("validated", false, false)]
    [InlineData("running", true, false)]
    [InlineData("failed", true, false)]
    [InlineData("committed", false, true)]
    public async Task AbruptProcessDeathAndRestart(string stage, bool interrupted, bool committed)
    {
        using var seed = new TestData();
        using var copy = new TestData();
        Guid session;
        using (var store = seed.Open())
        {
            var engine = new DrawEngine(store);
            session = engine.Snapshot.SessionId;
            engine.Draw(new(19, 19));
        }
        foreach (var file in Directory.GetFiles(seed.Folder))
            File.Copy(file, Path.Combine(copy.Folder, Path.GetFileName(file)));

        using var child = Process.Start(new ProcessStartInfo("dotnet")
        {
            ArgumentList = { typeof(CrashProbe).Assembly.Location, "--crash-probe", copy.Folder, stage },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await child.WaitForExitAsync(timeout.Token); }
        finally { if (!child.HasExited) child.Kill(); }
        string output = await child.StandardOutput.ReadToEndAsync();
        Assert.True(output.Contains($"ready-{stage}"), await child.StandardError.ReadToEndAsync());
        Assert.NotEqual(0, child.ExitCode);

        using var reopened = copy.Open();
        var restored = new DrawEngine(reopened);
        Assert.Equal(session, restored.Snapshot.SessionId);
        Assert.Equal(interrupted, restored.Interrupted);
        Assert.Equal(committed ? 2 : 1, restored.History().Count);
        if (interrupted)
        {
            Assert.Null(restored.Snapshot.Current);
            Assert.Equal(DrawPhase.Idle, restored.Snapshot.Phase);
        }
        else if (committed)
        {
            Assert.False(restored.Snapshot.Revealed);
            Assert.Equal(81, restored.Snapshot.Current!.Numbers.Single());
            Assert.Throws<InvalidOperationException>(() => restored.Start(new(1, 100)));
            restored.MarkRevealed();
            Assert.True(restored.History().Last().Revealed);
            Assert.Equal(2, restored.History().Count);
        }
        else Assert.Equal(19, restored.Snapshot.Current!.Numbers.Single());
    }
}
