using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Runtimes;
using LL.Infrastructure.System;
using LL.Infrastructure.Updates;

namespace LL.Infrastructure.Runtimes;

/// <summary>
/// Fetches official <c>runtimes-catalog/*.json</c> manifests from the LL GitHub repository into
/// <see cref="WorkspacePaths.RemoteRuntimeCatalogDirectory"/> so catalog updates (e.g. a runtime marked down)
/// take effect without shipping a new LL release. User overrides in <see cref="WorkspacePaths.UserRuntimeCatalogDirectory"/>
/// always keep higher precedence.
/// </summary>
public sealed class RuntimeCatalogSyncService : IRuntimeCatalogSyncService
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly HttpClient _httpClient;
    private readonly WorkspacePaths _paths;
    private readonly IRuntimeCatalogService _catalogService;
    private readonly SelfUpdateRepositoryOptions _repo;
    private readonly string _branch;

    public RuntimeCatalogSyncService(
        HttpClient httpClient,
        WorkspacePaths paths,
        IRuntimeCatalogService catalogService,
        SelfUpdateRepositoryOptions? repo = null,
        string branch = "main")
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(catalogService);

        _httpClient = httpClient;
        _paths = paths;
        _catalogService = catalogService;
        _repo = repo ?? new SelfUpdateRepositoryOptions();
        _branch = string.IsNullOrWhiteSpace(branch) ? "main" : branch.Trim();
    }

    public async Task<Result<RuntimeCatalogSyncOutcome>> SyncAsync(CancellationToken cancellationToken = default)
    {
        string listUrl = $"https://api.github.com/repos/{_repo.Owner.Trim()}/{_repo.Repository.Trim()}/contents/runtimes-catalog?ref={Uri.EscapeDataString(_branch)}";

        try
        {
            using HttpRequestMessage listReq = new(HttpMethod.Get, listUrl);
            listReq.Headers.UserAgent.Add(new ProductInfoHeaderValue("LL-LarpLauncher", "1.0"));
            listReq.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using HttpResponseMessage listResp = await _httpClient.SendAsync(listReq, cancellationToken).ConfigureAwait(false);
            if (!listResp.IsSuccessStatusCode)
            {
                return Result<RuntimeCatalogSyncOutcome>.Failure(
                    GitHubReleaseClient.HttpError(listResp));
            }

            await using Stream listStream = await listResp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using JsonDocument doc = await JsonDocument.ParseAsync(listStream, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return Result<RuntimeCatalogSyncOutcome>.Failure(
                    "catalog_sync.invalid_payload",
                    "Expected a JSON array from GitHub Contents API.");
            }

            Directory.CreateDirectory(_paths.RemoteRuntimeCatalogDirectory);
            HashSet<string> remoteNames = new(StringComparer.OrdinalIgnoreCase);
            List<string> skipped = [];
            int updated = 0;
            int unchanged = 0;

            foreach (JsonElement item in doc.RootElement.EnumerateArray())
            {
                string? type = item.TryGetProperty("type", out JsonElement tEl) && tEl.ValueKind == JsonValueKind.String ? tEl.GetString() : null;
                string? name = item.TryGetProperty("name", out JsonElement nEl) && nEl.ValueKind == JsonValueKind.String ? nEl.GetString() : null;
                string? downloadUrl = item.TryGetProperty("download_url", out JsonElement dEl) && dEl.ValueKind == JsonValueKind.String ? dEl.GetString() : null;
                long size = item.TryGetProperty("size", out JsonElement sEl) && sEl.TryGetInt64(out long parsedSize) ? parsedSize : 0;

                if (!string.Equals(type, "file", StringComparison.OrdinalIgnoreCase)
                    || string.IsNullOrWhiteSpace(name)
                    || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Block path traversal or odd filenames.
                string safeName = Path.GetFileName(name);
                if (!string.Equals(safeName, name, StringComparison.Ordinal) || size > JsonRuntimeCatalogService.MaxManifestBytes)
                {
                    skipped.Add(name);
                    continue;
                }

                if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out Uri? fileUri) || fileUri.Scheme != Uri.UriSchemeHttps)
                {
                    skipped.Add(name);
                    continue;
                }

                using HttpRequestMessage fileReq = new(HttpMethod.Get, fileUri);
                fileReq.Headers.UserAgent.Add(new ProductInfoHeaderValue("LL-LarpLauncher", "1.0"));
                using HttpResponseMessage fileResp = await _httpClient.SendAsync(fileReq, cancellationToken).ConfigureAwait(false);
                if (!fileResp.IsSuccessStatusCode)
                {
                    skipped.Add(name);
                    continue;
                }

                string json = await fileResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (Encoding.UTF8.GetByteCount(json) > JsonRuntimeCatalogService.MaxManifestBytes)
                {
                    skipped.Add(name);
                    continue;
                }

                Result<RuntimeManifest> parsed = RuntimeManifestParser.Parse(json, isBuiltIn: true);
                if (parsed.IsFailure
                    || !string.Equals(Path.GetFileNameWithoutExtension(safeName), parsed.Value.Id, StringComparison.OrdinalIgnoreCase))
                {
                    skipped.Add(name);
                    continue;
                }

                remoteNames.Add(safeName);
                string targetPath = Path.Combine(_paths.RemoteRuntimeCatalogDirectory, safeName);
                if (File.Exists(targetPath))
                {
                    string existing = await File.ReadAllTextAsync(targetPath, Utf8NoBom, cancellationToken).ConfigureAwait(false);
                    if (string.Equals(existing, json, StringComparison.Ordinal))
                    {
                        unchanged++;
                        continue;
                    }
                }

                string tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
                await File.WriteAllTextAsync(tempPath, json, Utf8NoBom, cancellationToken).ConfigureAwait(false);
                File.Move(tempPath, targetPath, overwrite: true);
                updated++;
            }

            bool pruned = false;
            foreach (string existingFile in Directory.GetFiles(_paths.RemoteRuntimeCatalogDirectory, "*.json", SearchOption.TopDirectoryOnly))
            {
                if (!remoteNames.Contains(Path.GetFileName(existingFile)))
                {
                    File.Delete(existingFile);
                    pruned = true;
                }
            }

            if (updated > 0 || pruned)
            {
                await _catalogService.ReloadAsync(cancellationToken).ConfigureAwait(false);
            }

            return Result<RuntimeCatalogSyncOutcome>.Success(new RuntimeCatalogSyncOutcome(updated, unchanged, skipped));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result<RuntimeCatalogSyncOutcome>.Failure("catalog_sync.failed", ex.Message);
        }
    }
}
