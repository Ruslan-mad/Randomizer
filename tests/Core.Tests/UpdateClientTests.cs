using System.Net;
using System.Text;
using Randomizer.Core.Updates;
using Xunit;
using static Core.Tests.UpdateTestServer;

namespace Core.Tests;

public sealed class UpdateClientTests
{
    internal static readonly Version Current = new(1, 0, 0, 0);

    [Theory]
    [InlineData("owner/Randomizer")]
    [InlineData("  https://github.com/owner/Randomizer/  ")]
    [InlineData("https://GITHUB.COM/owner/Randomizer.git")]
    public void NormalizesOnlyRepositoryNames(string input) =>
        Assert.Equal(Repository, GitHubUpdateClient.NormalizeRepository(input));

    [Theory]
    [InlineData("")]
    [InlineData("http://github.com/owner/repo")]
    [InlineData("https://github.com.example.com/owner/repo")]
    [InlineData("https://login@github.com/owner/repo")]
    [InlineData("https://github.com:443/owner/repo")]
    [InlineData("https://github.com/a/../owner/repo")]
    [InlineData("owner/..")]
    [InlineData("-owner/repo")]
    [InlineData("owner/a/b")]
    [InlineData("owner/repo?x=1")]
    [InlineData("owner/repo#tag")]
    [InlineData("owner/%2f..")]
    [InlineData(@"owner\repo")]
    [InlineData("owner/repo//")]
    public void RefusesAmbiguousRepository(string input) =>
        Assert.Throws<ArgumentException>(() => GitHubUpdateClient.NormalizeRepository(input));

    [Fact]
    public async Task CheckRequestsOnlyMetadataAndReturnsReleaseDetails()
    {
        var server = new UpdateTestServer();
        using var client = new GitHubUpdateClient(server);
        var release = await client.CheckAsync(Repository, Current);
        Assert.NotNull(release);
        Assert.Equal(Repository, release.Repository);
        Assert.Equal("v1.2.3", release.Tag);
        Assert.Equal(new Version(1, 2, 3), release.Version);
        Assert.Equal("Описание выпуска", release.Notes);
        Assert.Equal(server.Archive.Length, release.ArchiveSize);
        Assert.Equal(2026, release.PublishedAt!.Value.Year);
        Assert.Equal("https://github.com/owner/Randomizer/releases/tag/v1.2.3", release.ReleaseUrl.AbsoluteUri);
        Assert.Equal(new[] { Api }, server.Calls);
    }

    [Theory]
    [InlineData("1.2.3", false, false)]
    [InlineData("1.2.3.0", false, false)]
    [InlineData("1.2.4", false, false)]
    [InlineData("1.10.0", false, false)]
    [InlineData("1.0", true, false)]
    [InlineData("1.0", false, true)]
    public async Task IgnoresOlderEqualAndUnpublishedVersions(string current, bool draft, bool preview)
    {
        var server = new UpdateTestServer();
        server.Json["draft"] = draft;
        server.Json["prerelease"] = preview;
        server.Json["assets"] = null;
        using var client = new GitHubUpdateClient(server);
        Assert.Null(await client.CheckAsync(Repository, Version.Parse(current)));
        Assert.Single(server.Calls);
    }

    [Theory]
    [InlineData("1.2.3")]
    [InlineData("v1.2.3-beta")]
    [InlineData("v1.2.3.4")]
    [InlineData("v1.02.3")]
    [InlineData("v2147483648.0.0")]
    [InlineData("v1.2.3/../test")]
    public async Task RefusesInvalidStableTags(string tag)
    {
        var server = new UpdateTestServer();
        server.Json["tag_name"] = tag;
        using var client = new GitHubUpdateClient(server);
        await Assert.ThrowsAsync<InvalidDataException>(() => client.CheckAsync(Repository, Current));
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("missing")]
    [InlineData("foreign-repo")]
    [InlineData("foreign-host")]
    [InlineData("wrong-tag")]
    [InlineData("wrong-name")]
    [InlineData("bad-digest")]
    [InlineData("oversize")]
    [InlineData("oversize-checksum")]
    [InlineData("uploading")]
    public async Task RefusesUntrustedAssetMetadataBeforeDownload(string problem)
    {
        var server = new UpdateTestServer();
        var zip = server.Assets[0]!;
        var sha = server.Assets[1]!;
        switch (problem)
        {
            case "duplicate": server.Assets.Add(zip.DeepClone()); break;
            case "missing": server.Assets.RemoveAt(1); break;
            case "foreign-repo": zip["browser_download_url"] = server.Url.Replace("owner", "someone"); break;
            case "foreign-host": zip["browser_download_url"] = server.Url.Replace("github.com", "github.com.example.com"); break;
            case "wrong-tag": sha["browser_download_url"] = server.Url.Replace("v1.2.3", "v2.0.0") + ".sha256"; break;
            case "wrong-name": sha["browser_download_url"] = server.Url; break;
            case "bad-digest": sha["digest"] = "md5:0000"; break;
            case "oversize": zip["size"] = 256L * 1024 * 1024 + 1; break;
            case "oversize-checksum": sha["size"] = 513; break;
            case "uploading": zip["state"] = "new"; break;
        }
        using var client = new GitHubUpdateClient(server);
        await Assert.ThrowsAsync<InvalidDataException>(() => client.CheckAsync(Repository, Current));
        Assert.Single(server.Calls);
    }

    [Theory]
    [InlineData(404, "не найден")]
    [InlineData(403, "ограничил")]
    [InlineData(429, "ограничил")]
    [InlineData(503, "503")]
    public async Task ReportsPublicApiErrors(int status, string message)
    {
        var server = new UpdateTestServer { Respond = _ => new HttpResponseMessage((HttpStatusCode)status) };
        using var client = new GitHubUpdateClient(server);
        var error = await Assert.ThrowsAsync<IOException>(() => client.CheckAsync(Repository, Current));
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public async Task NetworkFailureTimeoutAndManualCancellationAreDistinct()
    {
        var server = new UpdateTestServer { Respond = _ => throw new HttpRequestException("offline") };
        using var client = new GitHubUpdateClient(server, TimeSpan.FromMilliseconds(100));
        var error = await Assert.ThrowsAsync<IOException>(() => client.CheckAsync(Repository, Current));
        Assert.Contains("интернету", error.Message);
        server.Hang = true;
        await Assert.ThrowsAsync<TimeoutException>(() => client.CheckAsync(Repository, Current));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.CheckAsync(Repository, Current, cancelled.Token));
        Assert.Equal(2, server.Calls.Count);
    }

    [Theory]
    [InlineData("bad-json")]
    [InlineData("empty-json")]
    [InlineData("oversize")]
    [InlineData("redirect")]
    public async Task RejectsInvalidApiBodyAndRedirects(string problem)
    {
        var server = new UpdateTestServer
        {
            Respond = _ => problem == "redirect" ? Redirect(Cdn) :
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(problem switch
                    {
                        "oversize" => new string('a', 1024 * 1024 + 1),
                        "empty-json" => "{}",
                        _ => "{"
                    }, Encoding.UTF8)
                }
        };
        using var client = new GitHubUpdateClient(server);
        await Assert.ThrowsAsync<InvalidDataException>(() => client.CheckAsync(Repository, Current));
        Assert.Single(server.Calls);
    }
}
