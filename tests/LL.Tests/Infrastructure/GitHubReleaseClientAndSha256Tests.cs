using System.Globalization;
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

    [Fact]
    public async Task FetchReleasesAsync_Http404_ReturnsNotFoundErrorCode()
    {
        using HttpClient http = new(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));

        Result<IReadOnlyList<LarpReleaseInfo>> result = await new GitHubReleaseClient(http).FetchReleasesAsync("Androtim", "MiniXS");

        Assert.True(result.IsFailure);
        Assert.Equal("github.not_found", result.Error?.Code);
    }

    private static string ReleaseJson(string tag, string publishedAt, bool prerelease = false) => $$"""
        {
          "tag_name": "{{tag}}",
          "name": "{{tag}}",
          "draft": false,
          "prerelease": {{(prerelease ? "true" : "false")}},
          "published_at": "{{publishedAt}}",
          "body": "",
          "assets": [
            { "name": "larp-{{tag}}-windows-FULL.zip", "size": 10, "browser_download_url": "https://example.invalid/{{tag}}.zip", "digest": "sha256:{{new string('d', 64)}}" }
          ]
        }
        """;

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    /// <summary>
    /// larpcity/larp answers <c>[]</c> on <c>/releases</c> although its releases resolve by tag (seen on 2026-12-09):
    /// the client reads them through <c>/tags</c>, skips tags without a release and keeps <c>/releases/latest</c> once.
    /// </summary>
    [Fact]
    public async Task FetchReleasesAsync_EmptyReleaseList_FallsBackToReleasesByTag()
    {
        List<string> requested = [];
        using HttpClient http = new(new StubHttpMessageHandler(request =>
        {
            string path = request.RequestUri!.PathAndQuery;
            lock (requested)
            {
                requested.Add(path);
            }

            return path switch
            {
                "/repos/larpcity/larp/releases?per_page=30" => Json("[]"),
                "/repos/larpcity/larp/tags?per_page=24" => Json("""[{ "name": "v2026.12.05-enhanced" }, { "name": "v1.3.1-rc.3" }, { "name": "v1.3.0" }]"""),
                "/repos/larpcity/larp/releases/latest" => Json(ReleaseJson("v1.3.0", "2026-12-01T00:00:00Z")),
                "/repos/larpcity/larp/releases/tags/v1.3.0" => Json(ReleaseJson("v1.3.0", "2026-12-01T00:00:00Z")),
                "/repos/larpcity/larp/releases/tags/v1.3.1-rc.3" => Json(ReleaseJson("v1.3.1-rc.3", "2026-12-08T00:00:00Z", prerelease: true)),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        }));

        GitHubReleaseClient client = new(http);
        Result<IReadOnlyList<LarpReleaseInfo>> result = await client.FetchReleasesAsync("larpcity", "larp");

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal(["v1.3.1-rc.3", "v1.3.0"], result.Value.Select(r => r.TagName));
        Assert.True(result.Value[0].IsPrerelease);
        Assert.NotNull(result.Value[1].Assets.Single().Sha256Digest);
        Assert.Contains("/repos/larpcity/larp/releases/tags/v2026.12.05-enhanced", requested);
    }

    [Fact]
    public async Task FetchReleasesAsync_CachesSuccessfulListsForTenMinutes()
    {
        int calls = 0;
        using HttpClient http = new(new StubHttpMessageHandler(_ =>
        {
            Interlocked.Increment(ref calls);
            return Json($"[{ReleaseJson("v1.0.0", "2026-12-01T00:00:00Z")}]");
        }));
        ManualTimeProvider time = new(DateTimeOffset.Parse("2026-12-09T12:00:00Z", CultureInfo.InvariantCulture));
        GitHubReleaseClient client = new(http, time);

        await client.FetchReleasesAsync("manoel0810", "LL");
        time.Now += TimeSpan.FromMinutes(9);
        Result<IReadOnlyList<LarpReleaseInfo>> cached = await client.FetchReleasesAsync("manoel0810", "LL");
        Assert.Equal(1, calls);
        Assert.Equal("v1.0.0", cached.Value.Single().TagName);

        time.Now += TimeSpan.FromMinutes(2);
        await client.FetchReleasesAsync("manoel0810", "LL");
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "0", "github.rate_limited")]
    [InlineData((HttpStatusCode)429, null, "github.rate_limited")]
    [InlineData(HttpStatusCode.Forbidden, null, "github.http_error")]
    [InlineData(HttpStatusCode.InternalServerError, null, "github.http_error")]
    public async Task FetchReleasesAsync_ReportsRateLimitSeparately(HttpStatusCode status, string? remaining, string expectedCode)
    {
        using HttpClient http = new(new StubHttpMessageHandler(_ =>
        {
            HttpResponseMessage response = new(status);
            if (remaining is not null)
            {
                response.Headers.Add("X-RateLimit-Remaining", remaining);
            }

            return response;
        }));

        Result<IReadOnlyList<LarpReleaseInfo>> result = await new GitHubReleaseClient(http).FetchReleasesAsync("larpcity", "larp");

        Assert.Equal(expectedCode, result.Error?.Code);
    }

    /// <summary>
    /// git.larpcity.xyz (Forgejo 17) pages releases 50 at a time and publishes no per-asset digest; the client
    /// reads both pages (64 releases on 2026-12-10), keeps the notes' checksum table and caches the answer.
    /// </summary>
    [Fact]
    public async Task FetchForgejoReleasesAsync_ReadsBothPagesFromTheServersApi()
    {
        string hash = new('A', 64);
        string Page(int from, int count) => "[" + string.Join(",", Enumerable.Range(from, count).Select(i => $$"""
            {
              "tag_name": "v1.{{i}}.0",
              "name": "LarpCity v1.{{i}}.0",
              "draft": false,
              "prerelease": false,
              "published_at": "2026-11-{{(i % 28) + 1:00}}T00:00:00Z",
              "body": "larp-v1.{{i}}.0-windows-FULL.zip   {{hash}}",
              "assets": [
                { "id": {{i}}, "name": "larp-v1.{{i}}.0-windows-FULL.zip", "size": 10, "uuid": "x", "type": "attachment",
                  "browser_download_url": "https://git.larpcity.xyz/larpcity/larp/releases/download/v1.{{i}}.0/larp-v1.{{i}}.0-windows-FULL.zip" }
              ]
            }
            """)) + "]";

        List<string> requested = [];
        using HttpClient http = new(new StubHttpMessageHandler(request =>
        {
            requested.Add(request.RequestUri!.ToString());
            return request.RequestUri!.Query switch
            {
                "?limit=50&page=1" => Json(Page(0, 50)),
                "?limit=50&page=2" => Json(Page(50, 14)),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        }));
        GitHubReleaseClient client = new(http);

        Result<IReadOnlyList<LarpReleaseInfo>> result = await client.FetchForgejoReleasesAsync(new Uri("https://git.larpcity.xyz/"), "larpcity", "larp");
        await client.FetchForgejoReleasesAsync(new Uri("https://git.larpcity.xyz"), "larpcity", "larp");

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal(64, result.Value.Count);
        Assert.Equal(
            ["https://git.larpcity.xyz/api/v1/repos/larpcity/larp/releases?limit=50&page=1",
             "https://git.larpcity.xyz/api/v1/repos/larpcity/larp/releases?limit=50&page=2"],
            requested);
        ReleaseAssetInfo asset = result.Value.Single(r => r.TagName == "v1.3.0").Assets.Single();
        Assert.StartsWith("https://git.larpcity.xyz/", asset.DownloadUrl, StringComparison.Ordinal);
        Assert.NotNull(asset.Sha256Digest);
    }

    [Fact]
    public async Task FetchForgejoReleasesAsync_RefusesPlainHttp()
    {
        using HttpClient http = new(new StubHttpMessageHandler(_ => throw new InvalidOperationException("no request expected")));

        Result<IReadOnlyList<LarpReleaseInfo>> result = await new GitHubReleaseClient(http)
            .FetchForgejoReleasesAsync(new Uri("http://git.larpcity.xyz/"), "larpcity", "larp");

        Assert.Equal("forge.invalid_url", result.Error?.Code);
    }

    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
