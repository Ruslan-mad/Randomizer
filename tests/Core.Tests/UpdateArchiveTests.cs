using System.Net;
using System.Text;
using Randomizer.Core.Updates;
using Xunit;
using static Core.Tests.UpdateTestServer;

namespace Core.Tests;

public sealed class UpdateArchiveTests : IDisposable
{
    private readonly TestData _root = new();
    private readonly string _data;
    private readonly string _live;

    public UpdateArchiveTests()
    {
        _data = Directory.CreateDirectory(Path.Combine(_root.Folder, "Data")).FullName;
        File.WriteAllText(Path.Combine(_data, "settings.json"), "original data");
        _live = Path.Combine(_root.Folder, "Randomizer.exe");
        File.WriteAllText(_live, "live");
    }

    public void Dispose()
    {
        try
        {
            Assert.Equal("live", File.ReadAllText(_live));
            Assert.Equal("original data", File.ReadAllText(Path.Combine(_data, "settings.json")));
            Assert.Single(Directory.GetFileSystemEntries(_data));
        }
        finally { _root.Dispose(); }
    }

    private sealed class ProgressSink(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }

    private sealed class NetworkBody(byte[] content) : MemoryStream(content)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
    }

    [Fact]
    public async Task StreamWithoutContentLengthCannotExceedDeclaredSize()
    {
        var server = new UpdateTestServer();
        server.Respond = address => address != Cdn ? null : new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new NetworkBody([.. server.Archive, 0]))
        };
        await ExpectRejection(server);
    }

    private static async Task<UpdateRelease> FindAsync(GitHubUpdateClient client) =>
        Assert.IsType<UpdateRelease>(await client.CheckAsync(Repository, UpdateClientTests.Current));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VerifiedPackageIsExtractedIntoFreshDirectory(bool digest)
    {
        var server = new UpdateTestServer();
        if (!digest)
            foreach (var asset in server.Assets) asset!.AsObject().Remove("digest");
        using var client = new GitHubUpdateClient(server);
        var release = await FindAsync(client);
        long received = 0;
        var staged = await client.StageAsync(release, _root.Folder, progress: new ProgressSink(n => received = n));
        Assert.Equal(release.ArchiveSize, received);
        Assert.Equal(new[] { Api, server.Url + ".sha256", server.Url, Cdn }, server.Calls);
        Assert.StartsWith(Path.Combine(_root.Folder, ".randomizer-update-"), staged.DirectoryPath);
        Assert.Equal(3, Directory.GetFileSystemEntries(staged.DirectoryPath).Length);
        Assert.Equal(3, staged.Hashes.Count);
        foreach (var name in Names)
        {
            string file = Path.Combine(staged.DirectoryPath, name);
            Assert.Equal("Файл " + name, File.ReadAllText(file));
            Assert.Equal(Hash(File.ReadAllBytes(file)), staged.Hashes[name]);
        }
        var again = await client.StageAsync(release, _root.Folder);
        Assert.NotEqual(staged.DirectoryPath, again.DirectoryPath);
    }

    [Theory]
    [InlineData("https://example.com/asset")]
    [InlineData("http://release-assets.githubusercontent.com/download")]
    [InlineData("https://release-assets.githubusercontent.com.example.com/download")]
    [InlineData("https://release-assets.githubusercontent.com:8443/download")]
    [InlineData("https://login@release-assets.githubusercontent.com/download")]
    [InlineData("https://github.com/other/project/releases/download/v1.2.3/test.zip")]
    [InlineData("/some/file")]
    public async Task UnsafeRedirectIsNeverFollowed(string address)
    {
        var server = new UpdateTestServer();
        server.Respond = url => url == server.Url ? Redirect(address) : null;
        await ExpectRejection(server);
        Assert.Equal(server.Url, server.Calls.Last());
    }

    [Fact]
    public async Task RedirectLoopIsBounded()
    {
        var server = new UpdateTestServer { Respond = url => url == Cdn ? Redirect(Cdn) : null };
        await ExpectRejection(server);
        Assert.Equal(6, server.Calls.Count);
    }

    [Theory]
    [InlineData("checksum")]
    [InlineData("manifest-name")]
    [InlineData("archive")]
    [InlineData("digest")]
    [InlineData("oversize")]
    [InlineData("truncated")]
    public async Task CorruptOrIncompleteDownloadLeavesNoFiles(string problem)
    {
        var server = new UpdateTestServer();
        switch (problem)
        {
            case "checksum": server.Checksum[0] ^= 1; break;
            case "manifest-name":
                server.Assets[1]!["digest"] = null;
                server.Checksum = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(server.Checksum).Replace("Randomizer", "Xandomizer"));
                break;
            case "archive":
                server.Assets[0]!["digest"] = null;
                server.Archive[42] ^= 1;
                break;
            case "digest": server.Assets[0]!["digest"] = "sha256:" + new string('0', 64); break;
            case "oversize": server.Archive = [.. server.Archive, 1]; break;
            case "truncated": server.Archive = server.Archive[..^2]; break;
        }
        await ExpectRejection(server);
    }

    [Fact]
    public async Task CancellationDuringDownloadCleansUpTemporaryFiles()
    {
        using var source = new CancellationTokenSource();
        var server = new UpdateTestServer();
        using var client = new GitHubUpdateClient(server);
        var release = await FindAsync(client);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.StageAsync(release, _root.Folder, source.Token, new ProgressSink(_ => source.Cancel())));
        AssertNoStagedUpdate();
    }

    [Theory]
    [InlineData("../Randomizer.exe")]
    [InlineData("/Randomizer.exe")]
    [InlineData("Randomizer-1.2.3-win-x64/../Randomizer.exe")]
    [InlineData("Randomizer-1.2.3-win-x64/Инструкция.txt")]
    [InlineData("Randomizer-1.2.3-win-x64/Data/settings.json")]
    [InlineData("Randomizer-1.2.3-win-x64/Randomizer.exe:zone")]
    [InlineData("Randomizer-1.2.3-win-x64/randomizer.exe")]
    [InlineData("Randomizer-1.2.2-win-x64/Randomizer.exe")]
    [InlineData(@"Randomizer-1.2.3-win-x64\Randomizer.exe")]
    public Task OnlyExactPortablePathsAreAccepted(string path) =>
        ExpectRejection(new UpdateTestServer(CreateZip(path)));

    [Fact]
    public async Task ValidDigestCannotOverrideZipStructureAndSizeChecks()
    {
        await ExpectRejection(new UpdateTestServer([1, 2, 3]));
        await ExpectRejection(new UpdateTestServer(CreateZip(extra: true)));
        await ExpectRejection(new UpdateTestServer(CreateZip(symlink: true)));
        await ExpectRejection(new UpdateTestServer(CreateZip(large: true)));
    }

    private async Task ExpectRejection(UpdateTestServer server)
    {
        using var client = new GitHubUpdateClient(server);
        var release = await FindAsync(client);
        await Assert.ThrowsAsync<InvalidDataException>(() => client.StageAsync(release, _root.Folder));
        AssertNoStagedUpdate();
    }

    private void AssertNoStagedUpdate() =>
        Assert.Empty(Directory.GetFileSystemEntries(_root.Folder, ".randomizer-update-*"));
}
