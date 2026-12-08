using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using LL.Core.Common;
using LL.Core.Updates;

namespace LL.Infrastructure.Updates;

public interface IGitHubReleaseClient
{
    public Task<Result<IReadOnlyList<LarpReleaseInfo>>> FetchReleasesAsync(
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
public sealed partial class GitHubReleaseClient : IGitHubReleaseClient
{
    private readonly HttpClient _httpClient;

    public GitHubReleaseClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
    }

    public async Task<Result<IReadOnlyList<LarpReleaseInfo>>> FetchReleasesAsync(
        string owner,
        string repository,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(repository);

        string url = $"https://api.github.com/repos/{owner.Trim()}/{repository.Trim()}/releases?per_page=15";

        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, url);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("LL-LarpLauncher", "1.0"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return Result<IReadOnlyList<LarpReleaseInfo>>.Failure(
                    "github.http_error",
                    $"GitHub Releases returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
            }

            await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return Result<IReadOnlyList<LarpReleaseInfo>>.Failure(
                    "github.invalid_payload",
                    "Expected JSON array from GitHub Releases API.");
            }

            List<LarpReleaseInfo> releases = [];
            foreach (JsonElement item in doc.RootElement.EnumerateArray())
            {
                if (item.TryGetProperty("draft", out JsonElement draftEl) && draftEl.ValueKind == JsonValueKind.True)
                {
                    continue;
                }

                string tag = GetString(item, "tag_name") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(tag))
                {
                    continue;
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
                            bodyDigests.TryGetValue(assetName, out string? digest);
                            assets.Add(new ReleaseAssetInfo(assetName, size, downloadUrl, digest));
                        }
                    }
                }

                releases.Add(new LarpReleaseInfo(tag, title, publishedAt, body, assets, prerelease));
            }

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

    internal static Dictionary<string, string> ExtractInlineDigests(string markdown)
    {
        Dictionary<string, string> digests = new(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return digests;
        }

        foreach (Match match in Sha256AssetRegex().Matches(markdown))
        {
            string hash = match.Groups["hash"].Value.ToLowerInvariant();
            string file = match.Groups["file"].Value.Trim();
            digests[file] = hash;
        }

        return digests;
    }

    private static string? GetString(JsonElement obj, string property) =>
        obj.TryGetProperty(property, out JsonElement el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    [GeneratedRegex(@"(?<hash>[0-9a-fA-F]{64})\s+\*?(?<file>[^\s\r\n]+)", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256AssetRegex();
}
