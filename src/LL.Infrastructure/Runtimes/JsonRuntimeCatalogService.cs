using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Runtimes;
using LL.Infrastructure.System;

namespace LL.Infrastructure.Runtimes;

/// <summary>
/// Reads <c>*.json</c> runtime manifests from the bundled and user catalog folders and merges them with
/// <see cref="RuntimeCatalog.Create"/>. A file that cannot be read, is too large, fails validation or whose name does not
/// match its <c>id</c> is reported in <see cref="RuntimeCatalogLoadReport.Issues"/> and skipped.
/// </summary>
public sealed class JsonRuntimeCatalogService : IRuntimeCatalogService
{
    /// <summary>Manifests are a few KB; anything far larger is not a manifest.</summary>
    public const long MaxManifestBytes = 256 * 1024;

    private readonly WorkspacePaths _paths;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private RuntimeCatalogLoadReport? _current;

    public JsonRuntimeCatalogService(WorkspacePaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
    }

    public async Task<RuntimeCatalogLoadReport> GetCatalogAsync(CancellationToken cancellationToken = default)
    {
        if (_current is { } cached)
        {
            return cached;
        }

        return await LoadAsync(force: false, cancellationToken).ConfigureAwait(false);
    }

    public Task<RuntimeCatalogLoadReport> ReloadAsync(CancellationToken cancellationToken = default) =>
        LoadAsync(force: true, cancellationToken);

    private async Task<RuntimeCatalogLoadReport> LoadAsync(bool force, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!force && _current is { } cached)
            {
                return cached;
            }

            List<RuntimeCatalogIssue> issues = [];
            List<RuntimeManifest> bundled = await ReadFolderAsync(_paths.BundledRuntimeCatalogDirectory, isBuiltIn: true, issues, cancellationToken).ConfigureAwait(false);
            List<RuntimeManifest> remote = await ReadFolderAsync(_paths.RemoteRuntimeCatalogDirectory, isBuiltIn: true, issues, cancellationToken).ConfigureAwait(false);
            List<RuntimeManifest> user = await ReadFolderAsync(_paths.UserRuntimeCatalogDirectory, isBuiltIn: false, issues, cancellationToken).ConfigureAwait(false);

            RuntimeCatalogLoadReport report = new(RuntimeCatalog.Create([.. bundled, .. remote], user), issues);
            _current = report;
            return report;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<List<RuntimeManifest>> ReadFolderAsync(
        string folder,
        bool isBuiltIn,
        List<RuntimeCatalogIssue> issues,
        CancellationToken cancellationToken)
    {
        List<RuntimeManifest> manifests = [];
        if (!Directory.Exists(folder))
        {
            return manifests;
        }

        string[] files;
        try
        {
            files = Directory.GetFiles(folder, "*.json", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            issues.Add(new RuntimeCatalogIssue(folder, ex.Message));
            return manifests;
        }

        foreach (string file in files.Order(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await ReadManifestAsync(file, isBuiltIn, issues, cancellationToken).ConfigureAwait(false) is { } manifest)
            {
                manifests.Add(manifest);
            }
        }

        return manifests;
    }

    private static async Task<RuntimeManifest?> ReadManifestAsync(
        string file,
        bool isBuiltIn,
        List<RuntimeCatalogIssue> issues,
        CancellationToken cancellationToken)
    {
        string json;
        try
        {
            if (new FileInfo(file).Length > MaxManifestBytes)
            {
                issues.Add(new RuntimeCatalogIssue(file, $"file is larger than {MaxManifestBytes / 1024} KB"));
                return null;
            }

            json = await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            issues.Add(new RuntimeCatalogIssue(file, ex.Message));
            return null;
        }

        Result<RuntimeManifest> parsed = RuntimeManifestParser.Parse(json, isBuiltIn);
        if (parsed.IsFailure)
        {
            issues.Add(new RuntimeCatalogIssue(file, parsed.Error!.Message));
            return null;
        }

        string expectedId = Path.GetFileNameWithoutExtension(file);
        if (!string.Equals(parsed.Value.Id, expectedId, StringComparison.Ordinal))
        {
            issues.Add(new RuntimeCatalogIssue(file, $"id '{parsed.Value.Id}' does not match the file name (expected '{expectedId}.json')"));
            return null;
        }

        return parsed.Value;
    }
}
