using System.Net;
using System.Text;
using LL.Core.Common;
using LL.Core.Updates;
using LL.Infrastructure.Updates;
using Xunit;

namespace LL.Tests.Infrastructure;

public sealed class GitHubReleaseClientAndSha256Tests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ll-gh-test-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task VerifyFileAsync_MatchingAndMismatchingDigest_ReturnsExpectedResults()
    {
        Directory.CreateDirectory(_tempDir);
        string file = Path.Combine(_tempDir, "payload.bin");
        await File.WriteAllTextAsync(file, "larp-launcher-payload", Encoding.UTF8);

        await using FileStream readStream = File.OpenRead(file);
        string expected = await Sha256Verifier.ComputeHexAsync(readStream);

        Result ok = await Sha256Verifier.VerifyFileAsync(file, expected.ToUpperInvariant());
        Result bad = await Sha256Verifier.VerifyFileAsync(file, new string('0', 64));

        Assert.True(ok.IsSuccess);
        Assert.True(bad.IsFailure);
        Assert.Equal("update.checksum_mismatch", bad.Error?.Code);
    }

    [Fact]
    public async Task FetchReleasesAsync_ValidGitHubJson_ParsesAssetsAndInlineSha256()
    {
        string digest = new('a', 64);
        string payload = $$"""
            [
              {
                "tag_name": "draft-1",
                "name": "Draft",
                "draft": true,
                "prerelease": false,
                "published_at": "2026-12-06T00:00:00Z",
                "body": "",
                "assets": []
              },
              {
                "tag_name": "amd-4.6",
                "name": "larp-amd 4.6",
                "draft": false,
                "prerelease": false,
                "published_at": "2026-12-07T10:00:00Z",
                "body": "**Shader recompile: yes**\n{{digest}}  larp-amd-4.6.zip",
                "assets": [
                  {
                    "name": "larp-amd-4.6.zip",
                    "size": 123456,
                    "browser_download_url": "https://example.invalid/larp-amd-4.6.zip"
                  }
                ]
              }
            ]
            """;

        using HttpClient http = new(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        }));

        GitHubReleaseClient client = new(http);
        Result<IReadOnlyList<LarpReleaseInfo>> result = await client.FetchReleasesAsync("iceboerg00", "larp-amd");

        Assert.True(result.IsSuccess);
        LarpReleaseInfo release = Assert.Single(result.Value);
        Assert.Equal("amd-4.6", release.TagName);
        Assert.Single(release.Assets);
        Assert.Equal(digest, release.Assets[0].Sha256Digest);
    }

    [Fact]
    public async Task FetchReleasesAsync_PrefersGitHubAssetDigestAndReadsNameFirstChecksumTables()
    {
        string apiDigest = new('b', 64);
        string notesDigest = new('C', 64);
        string payload = $$"""
            [
              {
                "tag_name": "v1.3.0",
                "name": "LarpCity v1.3.0",
                "prerelease": false,
                "published_at": "2026-12-07T10:00:00Z",
                "body": "### Checksums (SHA-256)\n```\nlarp-v1.3.0-windows-FULL.zip   {{notesDigest}}\nlarp-v1.3.0-windows-UPDATE.zip   {{notesDigest}}\n```",
                "assets": [
                  { "name": "larp-v1.3.0-windows-FULL.zip", "size": 1, "browser_download_url": "https://example.invalid/full.zip", "digest": "sha256:{{apiDigest}}" },
                  { "name": "larp-v1.3.0-windows-UPDATE.zip", "size": 1, "browser_download_url": "https://example.invalid/update.zip", "digest": null }
                ]
              }
            ]
            """;

        using HttpClient http = new(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        }));

        LarpReleaseInfo release = Assert.Single((await new GitHubReleaseClient(http).FetchReleasesAsync("larpcity", "larp")).Value);

        Assert.Equal(apiDigest, release.Assets[0].Sha256Digest);
        Assert.Equal(notesDigest.ToLowerInvariant(), release.Assets[1].Sha256Digest);
    }

    [Fact]
    public async Task DownloadFileAsync_ValidResponse_StreamsFileAndReportsProgress()
    {
        byte[] content = Encoding.UTF8.GetBytes("hello-release-zip-bytes");
        using HttpClient http = new(new StubHttpMessageHandler(_ =>
        {
            HttpResponseMessage resp = new(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(content)
            };
            resp.Content.Headers.ContentLength = content.Length;
            return resp;
        }));

        GitHubReleaseClient client = new(http);
        string dest = Path.Combine(_tempDir, "out.zip");
        List<double> reported = [];
        Progress<double> progress = new(reported.Add);

        Result result = await client.DownloadFileAsync("https://example.invalid/out.zip", dest, progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(content, await File.ReadAllBytesAsync(dest));
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
