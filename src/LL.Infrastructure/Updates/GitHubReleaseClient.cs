using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using LL.Core.Common;
using LL.Core.Runtimes;
using LL.Core.Updates;

namespace LL.Infrastructure.Updates;

public interface IGitHubReleaseClient
{
    public Task<Result<IReadOnlyList<LarpReleaseInfo>>> FetchReleasesAsync(
        string owner,
        string repository,
        CancellationToken cancellationToken = default);

    /// <summary>Releases of a repository on a Forgejo/Gitea server (<c>&lt;baseUrl&gt;/api/v1</c>), newest first.</summary>
    public Task<Result<IReadOnlyList<LarpReleaseInfo>>> FetchForgejoReleasesAsync(
        Uri baseUrl,
        string owner,
        string repository,
        CancellationToken cancellationToken = default);

    public Task<Result> DownloadFileAsync(
        string downloadUrl,
        string destinationFilePath,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);

    public Task<Result<string>> DownloadTextAsync(
        string url,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Lightweight GitHub Releases REST API client using <see cref="HttpClient"/>.
/// </summary>
/// <remarks>
/// LL calls the API anonymously (60 requests per hour per IP), so successful release lists are cached for
/// <see cref="CacheLifetime"/>. Some repositories (e.g. <c>larpcity/larp</c>) return an empty list from
/// <c>/releases</c> while their releases still resolve one by one; the client then reads them through
/// <c>/tags</c> and <c>/releases/tags/{tag}</c>.
/// </remarks>
public sealed class GitHubReleaseClient : IGitHubReleaseClient
{
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(10);

    internal const int ListPageSize = 30;
    internal const int MaxTagProbes = 24;
    private const int ProbeConcurrency = 4;
    internal const int ForgejoPageSize = 50;
    internal const int ForgejoMaxPages = 2;

    private readonly HttpClient _httpClient;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, CachedReleases> _cache = new(StringComparer.OrdinalIgnoreCase);

    public GitHubReleaseClient(HttpClient httpClient, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
        _time = timeProvider ?? TimeProvider.System;
    }

    public async Task<Result<IReadOnlyList<LarpReleaseInfo>>> FetchReleasesAsync(
        string owner,
        string repository,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(repository);

        string repoKey = $"{owner.Trim()}/{repository.Trim()}";
        DateTimeOffset now = _time.GetUtcNow();
        if (_cache.TryGetValue(repoKey, out CachedReleases? cached) && now - cached.FetchedAt < CacheLifetime)
        {
            return Result<IReadOnlyList<LarpReleaseInfo>>.Success(cached.Releases);
        }

        string api = $"https://api.github.com/repos/{repoKey}";

        try
        {
            Result<JsonDocument?> listResult = await GetJsonAsync($"{api}/releases?per_page={ListPageSize}", notFoundIsEmpty: false, cancellationToken)
                .ConfigureAwait(false);
            if (listResult.IsFailure)
            {
                return Result<IReadOnlyList<LarpReleaseInfo>>.Failure(listResult.Error!);
            }

            List<LarpReleaseInfo> releases;
            using (JsonDocument doc = listResult.Value!)
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    return Result<IReadOnlyList<LarpReleaseInfo>>.Failure(
                        "github.invalid_payload",
                        "Expected JSON array from GitHub Releases API.");
                }

                bool listIsEmpty = doc.RootElement.GetArrayLength() == 0;
                releases = [.. doc.RootElement.EnumerateArray().Select(ParseRelease).OfType<LarpReleaseInfo>()];

                if (listIsEmpty)
                {
                    Result<List<LarpReleaseInfo>> byTag = await FetchReleasesByTagAsync(api, cancellationToken).ConfigureAwait(false);
                    if (byTag.IsFailure)
                    {
                        return Result<IReadOnlyList<LarpReleaseInfo>>.Failure(byTag.Error!);
                    }

                    releases = byTag.Value;
                }
            }

            _cache[repoKey] = new CachedReleases(now, releases);
            return Result<IReadOnlyList<LarpReleaseInfo>>.Success(releases);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result<IReadOnlyList<LarpReleaseInfo>>.Failure("github.request_failed", ex.Message);
        }
    }

    /// <summary>
    /// Forgejo answers with the same release fields as GitHub (<c>tag_name</c>, <c>prerelease</c>, <c>assets[].browser_download_url</c>)
    /// but without per-asset digests, so checksums come from <c>SHA256SUMS.txt</c> or the notes. Pages hold at most 50.
    /// </summary>
    public async Task<Result<IReadOnlyList<LarpReleaseInfo>>> FetchForgejoReleasesAsync(
        Uri baseUrl,
        string owner,
        string repository,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(repository);
        if (baseUrl.Scheme != Uri.UriSchemeHttps)
        {
            return Result<IReadOnlyList<LarpReleaseInfo>>.Failure("forge.invalid_url", "The Forgejo server must use https.");
        }

        string origin = baseUrl.GetLeftPart(UriPartial.Authority);
        string repoPath = $"{Uri.EscapeDataString(owner.Trim())}/{Uri.EscapeDataString(repository.Trim())}";
        string cacheKey = $"{origin}/{repoPath}";
        DateTimeOffset now = _time.GetUtcNow();
        if (_cache.TryGetValue(cacheKey, out CachedReleases? cached) && now - cached.FetchedAt < CacheLifetime)
        {
            return Result<IReadOnlyList<LarpReleaseInfo>>.Success(cached.Releases);
        }

        try
        {
            List<LarpReleaseInfo> releases = [];
            for (int page = 1; page <= ForgejoMaxPages; page++)
            {
                Result<JsonDocument?> pageResult = await GetJsonAsync(
                    $"{origin}/api/v1/repos/{repoPath}/releases?limit={ForgejoPageSize}&page={page}",
                    notFoundIsEmpty: false,
                    cancellationToken).ConfigureAwait(false);
                if (pageResult.IsFailure)
                {
                    return Result<IReadOnlyList<LarpReleaseInfo>>.Failure(pageResult.Error!);
                }

                using JsonDocument doc = pageResult.Value!;
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    return Result<IReadOnlyList<LarpReleaseInfo>>.Failure(
                        "forge.invalid_payload",
                        "Expected JSON array from the Forgejo releases API.");
                }

                int count = doc.RootElement.GetArrayLength();
                releases.AddRange(doc.RootElement.EnumerateArray().Select(ParseRelease).OfType<LarpReleaseInfo>());
                if (count < ForgejoPageSize)
                {
                    break;
                }
            }

            IReadOnlyList<LarpReleaseInfo> ordered = [.. releases
                .DistinctBy(static r => r.TagName, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(static r => r.PublishedAt)];
            _cache[cacheKey] = new CachedReleases(now, ordered);
            return Result<IReadOnlyList<LarpReleaseInfo>>.Success(ordered);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result<IReadOnlyList<LarpReleaseInfo>>.Failure("forge.request_failed", ex.Message);
        }
    }

    /// <summary>Reads releases one tag at a time (newest tags first, plus <c>/releases/latest</c>), skipping tags without a release.</summary>
    private async Task<Result<List<LarpReleaseInfo>>> FetchReleasesByTagAsync(string api, CancellationToken cancellationToken)
    {
        Result<JsonDocument?> tagsResult = await GetJsonAsync($"{api}/tags?per_page={MaxTagProbes}", notFoundIsEmpty: false, cancellationToken)
            .ConfigureAwait(false);
        if (tagsResult.IsFailure)
        {
            return Result<List<LarpReleaseInfo>>.Failure(tagsResult.Error!);
        }

        List<string> urls = [$"{api}/releases/latest"];
        using (JsonDocument tagsDoc = tagsResult.Value!)
        {
            if (tagsDoc.RootElement.ValueKind == JsonValueKind.Array)
            {
                urls.AddRange(tagsDoc.RootElement.EnumerateArray()
                    .Select(t => GetString(t, "name"))
                    .Where(static name => !string.IsNullOrWhiteSpace(name))
                    .Take(MaxTagProbes)
                    .Select(name => $"{api}/releases/tags/{Uri.EscapeDataString(name!)}"));
            }
        }

        using SemaphoreSlim gate = new(ProbeConcurrency);
        Result<LarpReleaseInfo?>[] probes = await Task.WhenAll(urls.Select(async url =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                Result<JsonDocument?> one = await GetJsonAsync(url, notFoundIsEmpty: true, cancellationToken).ConfigureAwait(false);
                if (one.IsFailure)
                {
                    return Result<LarpReleaseInfo?>.Failure(one.Error!);
                }

                using JsonDocument? doc = one.Value;
                return Result<LarpReleaseInfo?>.Success(doc is null ? null : ParseRelease(doc.RootElement));
            }
            finally
            {
                gate.Release();
            }
        })).ConfigureAwait(false);

        List<LarpReleaseInfo> found = [.. probes
            .Where(static r => r.IsSuccess)
            .Select(static r => r.Value)
            .OfType<LarpReleaseInfo>()
            .DistinctBy(static r => r.TagName, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(static r => r.PublishedAt)];

        Error? firstError = probes.FirstOrDefault(static r => r.IsFailure)?.Error;
        return found.Count == 0 && firstError is not null
            ? Result<List<LarpReleaseInfo>>.Failure(firstError)
            : Result<List<LarpReleaseInfo>>.Success(found);
    }

    private async Task<Result<JsonDocument?>> GetJsonAsync(string url, bool notFoundIsEmpty, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, url);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("LL-LarpLauncher", "1.0"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json", 0.9));

        using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (notFoundIsEmpty && response.StatusCode == HttpStatusCode.NotFound)
        {
            return Result<JsonDocument?>.Success(null);
        }

        if (!response.IsSuccessStatusCode)
        {
            return Result<JsonDocument?>.Failure(HttpError(response));
        }

        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        return Result<JsonDocument?>.Success(doc);
    }

    /// <summary>GitHub answers 403 with <c>X-RateLimit-Remaining: 0</c> (or 429) once the anonymous hourly budget is spent.</summary>
    internal static Error HttpError(HttpResponseMessage response)
    {
        bool rateLimited = response.StatusCode == HttpStatusCode.TooManyRequests ||
                           (response.StatusCode == HttpStatusCode.Forbidden &&
                            response.Headers.TryGetValues("X-RateLimit-Remaining", out IEnumerable<string>? remaining) &&
                            remaining.FirstOrDefault() == "0");

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return new Error("github.not_found", $"GitHub Releases returned HTTP 404 ({response.ReasonPhrase}).");
        }

        return rateLimited
            ? new Error("github.rate_limited", $"GitHub API rate limit reached (HTTP {(int)response.StatusCode}).")
            : new Error("github.http_error", $"GitHub Releases returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
    }

    private static LarpReleaseInfo? ParseRelease(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object ||
            (item.TryGetProperty("draft", out JsonElement draftEl) && draftEl.ValueKind == JsonValueKind.True))
        {
            return null;
        }

        string tag = GetString(item, "tag_name") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(tag))
        {
            return null;
        }

        string title = GetString(item, "name") ?? tag;
        string body = GetString(item, "body") ?? string.Empty;
        bool prerelease = item.TryGetProperty("prerelease", out JsonElement preEl) && preEl.ValueKind == JsonValueKind.True;
        DateTimeOffset publishedAt = item.TryGetProperty("published_at", out JsonElement pubEl) &&
                                     pubEl.ValueKind == JsonValueKind.String &&
                                     DateTimeOffset.TryParse(pubEl.GetString(), out DateTimeOffset parsedDate)
            ? parsedDate
            : DateTimeOffset.MinValue;

        Dictionary<string, string> bodyDigests = ExtractInlineDigests(body);
        List<ReleaseAssetInfo> assets = [];

        if (item.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement assetEl in assetsEl.EnumerateArray())
            {
                string? assetName = GetString(assetEl, "name");
                string? downloadUrl = GetString(assetEl, "browser_download_url");
                long size = assetEl.TryGetProperty("size", out JsonElement sizeEl) && sizeEl.TryGetInt64(out long s)
                    ? s
                    : 0;

                if (!string.IsNullOrWhiteSpace(assetName) && !string.IsNullOrWhiteSpace(downloadUrl))
                {
                    // GitHub's own "digest" (sha256:<hex>, computed at upload) wins over a digest quoted in the notes.
                    bodyDigests.TryGetValue(assetName, out string? bodyDigest);
                    string? digest = ReleaseChecksums.Normalize(GetString(assetEl, "digest")) ?? bodyDigest;
                    assets.Add(new ReleaseAssetInfo(assetName, size, downloadUrl, digest));
                }
            }
        }

        return new LarpReleaseInfo(tag, title, publishedAt, body, assets, prerelease);
    }

    private sealed record CachedReleases(DateTimeOffset FetchedAt, IReadOnlyList<LarpReleaseInfo> Releases);

    public async Task<Result> DownloadFileAsync(
        string downloadUrl,
        string destinationFilePath,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return Result.Failure("download.invalid_url", "Download URL must use http or https.");
        }

        try
        {
            string? dir = Path.GetDirectoryName(destinationFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            using HttpRequestMessage request = new(HttpMethod.Get, uri);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("LL-LarpLauncher", "1.0"));

            using HttpResponseMessage response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return Result.Failure(
                    "download.http_error",
                    $"Download failed with HTTP {(int)response.StatusCode}.");
            }

            long? totalBytes = response.Content.Headers.ContentLength;
            await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using FileStream target = File.Create(destinationFilePath);

            byte[] buffer = new byte[81_920];
            long readTotal = 0;
            int bytesRead;

            while ((bytesRead = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                readTotal += bytesRead;

                if (totalBytes is > 0)
                {
                    progress?.Report(Math.Clamp((double)readTotal / totalBytes.Value, 0.0, 1.0));
                }
            }

            progress?.Report(1.0);
            return Result.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result.Failure("download.failed", ex.Message);
        }
    }

    public async Task<Result<string>> DownloadTextAsync(string url, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return Result<string>.Failure("download.invalid_url", "URL must use http or https.");
        }

        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, uri);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("LL-LarpLauncher", "1.0"));

            using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return Result<string>.Failure("download.http_error", $"HTTP {(int)response.StatusCode}");
            }

            string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return Result<string>.Success(text);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result<string>.Failure("download.failed", ex.Message);
        }
    }

    /// <summary>Digests quoted in release notes or a <c>SHA256SUMS</c> file, by file name (see <see cref="ReleaseChecksums.Parse"/>).</summary>
    internal static Dictionary<string, string> ExtractInlineDigests(string markdown) =>
        new(ReleaseChecksums.Parse(markdown), StringComparer.OrdinalIgnoreCase);

    private static string? GetString(JsonElement obj, string property) =>
        obj.TryGetProperty(property, out JsonElement el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;
}
