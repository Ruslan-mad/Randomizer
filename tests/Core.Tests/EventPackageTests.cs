using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Randomizer.Core;
using Xunit;

namespace Core.Tests;

public sealed class EventPackageTests
{
    [Fact]
    public async Task SaveOpenRoundTripAndIncrementalCheckpoint()
    {
        using var root = new TestRoot();
        string package = root.File("demo.randomizer");
        await using var session = await EventPackageSession.CreateAsync(root.File("sessions"));
        Seed(session.DataPath);
        byte[] media = Enumerable.Range(0, 256 * 1024).Select(i => (byte)(i * 13)).ToArray();
        string mediaPath = Path.Combine(session.DataPath, "Media", "clip.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(mediaPath)!);
        File.WriteAllBytes(mediaPath, media);
        using var store = new SqliteResultStore(session.DataPath);
        await session.SaveAsAsync(package, ["Media/clip.mp4"]);
        string original = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(package)));
        await Assert.ThrowsAnyAsync<IOException>(() => EventPackageSession.OpenAsync(package, root.File("other")));

        using (File.Open(mediaPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            File.WriteAllText(Path.Combine(session.DataPath, "appearance.json"), "{\"theme\":\"updated\"}");
            await session.CheckpointAsync(["Media/clip.mp4"]);
        }
        Assert.NotEqual(original, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(package))));
        await session.DisposeAsync();
        await using var opened = await EventPackageSession.OpenAsync(package, root.File("opened"));
        Assert.Equal(media, File.ReadAllBytes(Path.Combine(opened.DataPath, "Media", "clip.mp4")));
        Assert.Equal("updated", System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(opened.DataPath, "appearance.json"))).RootElement.GetProperty("theme").GetString());
    }

    [Fact]
    public async Task MissingReferencedMediaRollsBackPackageCheckpoint()
    {
        using var root = new TestRoot();
        string package = root.File("safe.randomizer");
        await using var session = await EventPackageSession.CreateAsync(root.File("sessions"));
        Seed(session.DataPath);
        string media = Path.Combine(session.DataPath, "Media", "clip.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(media)!);
        File.WriteAllBytes(media, [1, 2, 3, 4]);
        using var store = new SqliteResultStore(session.DataPath);
        await session.SaveAsAsync(package, ["Media/clip.mp4"]);
        byte[] before = File.ReadAllBytes(package);
        File.WriteAllText(Path.Combine(session.DataPath, "appearance.json"), "{\"theme\":\"unpublished\"}");
        File.Delete(media);
        await Assert.ThrowsAsync<FileNotFoundException>(() => session.CheckpointAsync(["Media/clip.mp4"]));
        Assert.Equal(before, File.ReadAllBytes(package));
    }

    [Fact]
    public async Task SaveAsCreatesIndependentSecondPackage()
    {
        using var root = new TestRoot();
        string firstPath = root.File("one.randomizer");
        string secondPath = root.File("two.randomizer");
        await using var first = await EventPackageSession.CreateAsync(root.File("session-one"));
        Seed(first.DataPath);
        Directory.CreateDirectory(Path.Combine(first.DataPath, "Photos"));
        File.WriteAllBytes(Path.Combine(first.DataPath, "Photos", "one.png"), [7, 8, 9]);
        using (var store = new SqliteResultStore(first.DataPath)) await first.SaveAsAsync(firstPath, ["Photos/one.png"]);
        await first.DisposeAsync();

        await using var second = await EventPackageSession.OpenAsync(firstPath, root.File("session-two"));
        await second.SaveAsAsync(secondPath, ["Photos/one.png"]);
        Assert.NotEqual(firstPath, second.PackagePath);
        Assert.True(File.Exists(secondPath));
        await second.DisposeAsync();
        await using var copy = await EventPackageSession.OpenAsync(secondPath, root.File("session-copy"));
        Assert.Equal(new byte[] { 7, 8, 9 }, File.ReadAllBytes(Path.Combine(copy.DataPath, "Photos", "one.png")));
    }

    [Fact]
    public async Task CheckpointRejectsUnsafeReferencesAndCorruptPackageCannotOpen()
    {
        using var root = new TestRoot();
        string package = root.File("broken.randomizer");
        await using var session = await EventPackageSession.CreateAsync(root.File("sessions"));
        Seed(session.DataPath);
        Directory.CreateDirectory(Path.Combine(session.DataPath, "Media"));
        File.WriteAllBytes(Path.Combine(session.DataPath, "Media", "clip.mp4"), [1, 2, 3, 4]);
        using var store = new SqliteResultStore(session.DataPath);
        await session.SaveAsAsync(package, ["Media/clip.mp4"]);
        byte[] before = File.ReadAllBytes(package);
        await Assert.ThrowsAsync<InvalidDataException>(() => session.CheckpointAsync(["Media/../../outside"]));
        Assert.Equal(before, File.ReadAllBytes(package));
        File.WriteAllBytes(package, [0, 1, 2, 3, 4]);
        await Assert.ThrowsAnyAsync<Exception>(() => EventPackageSession.OpenAsync(package, root.File("bad-session")));
    }

    [Fact]
    public async Task OpenRejectsPackageMissingManifestReferencedMedia()
    {
        using var root = new TestRoot();
        string package = root.File("missing-media.randomizer");
        await using (var session = await EventPackageSession.CreateAsync(root.File("sessions")))
        {
            Seed(session.DataPath);
            Directory.CreateDirectory(Path.Combine(session.DataPath, "Media"));
            File.WriteAllBytes(Path.Combine(session.DataPath, "Media", "clip.mp4"), [1, 2, 3]);
            using var store = new SqliteResultStore(session.DataPath);
            await session.SaveAsAsync(package, ["Media/clip.mp4"]);
        }
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = package }.ToString()))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "DELETE FROM entries WHERE path='Media/clip.mp4'";
            command.ExecuteNonQuery();
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => EventPackageSession.OpenAsync(package, root.File("opened")));
    }

    private static void Seed(string data)
    {
        File.WriteAllText(Path.Combine(data, "settings.json"), "{}");
        File.WriteAllText(Path.Combine(data, "appearance.json"), "{}");
        File.WriteAllText(Path.Combine(data, "sound.json"), "{}");
    }

    private sealed class TestRoot : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "randomizer-package-test-" + Guid.NewGuid().ToString("N"));
        public TestRoot() => Directory.CreateDirectory(Path);
        public string File(string name) => System.IO.Path.Combine(Path, name);
        public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
