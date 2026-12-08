using System.IO.Compression;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Updates;
using LL.Infrastructure.System;

namespace LL.Infrastructure.Updates;

public sealed record LarpRepositoryOptions(string Owner = "iceboerg00", string Repository = "larp-amd");

/// <summary>
/// Downloads, verifies, and extracts <c>larp-amd</c> runtime packages into versioned directories without touching <c>data/</c>.
/// </summary>
public sealed class LarpUpdateService : ILarpUpdateService
{
    private readonly IGitHubReleaseClient _releaseClient;
    private readonly ILarpRuntimeManager _runtimeManager;
    private readonly WorkspacePaths _paths;
    private readonly LarpRepositoryOptions _options;

    public LarpUpdateService(
        IGitHubReleaseClient releaseClient,
        ILarpRuntimeManager runtimeManager,
        WorkspacePaths paths,
        LarpRepositoryOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(releaseClient);
        ArgumentNullException.ThrowIfNull(runtimeManager);
        ArgumentNullException.ThrowIfNull(paths);

        _releaseClient = releaseClient;
        _runtimeManager = runtimeManager;
        _paths = paths;
        _options = options ?? new LarpRepositoryOptions();
    }

    public Task<Result<IReadOnlyList<LarpReleaseInfo>>> FetchReleasesAsync(CancellationToken cancellationToken = default) =>
        _releaseClient.FetchReleasesAsync(_options.Owner, _options.Repository, cancellationToken);

    public async Task<Result<string>> InstallReleaseAsync(
        LarpReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);

        ReleaseAssetInfo? archiveAsset = release.Assets.FirstOrDefault(
            static a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

        if (archiveAsset is null)
        {
            return Result<string>.Failure(
                "update.no_zip_asset",
                $"Release '{release.TagName}' does not contain a downloadable .zip archive.");
        }

        string stagingDir = Path.Combine(_paths.StagingDirectory, Guid.NewGuid().ToString("N"));
        string zipPath = Path.Combine(stagingDir, archiveAsset.Name);
        string extractDir = Path.Combine(stagingDir, "extracted");

        try
        {
            Directory.CreateDirectory(stagingDir);

            Result downloadResult = await _releaseClient.DownloadFileAsync(
                archiveAsset.DownloadUrl,
                zipPath,
                progress,
                cancellationToken).ConfigureAwait(false);

            if (downloadResult.IsFailure)
            {
                return Result<string>.Failure(downloadResult.Error!);
            }

            string? expectedSha = await ResolveExpectedSha256Async(release, archiveAsset, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(expectedSha))
            {
                Result verifyResult = await Sha256Verifier.VerifyFileAsync(zipPath, expectedSha, cancellationToken).ConfigureAwait(false);
                if (verifyResult.IsFailure)
                {
                    return Result<string>.Failure(verifyResult.Error!);
                }
            }

            ExtractZipSafely(zipPath, extractDir);

            // Preserve persistent user data/ outside versioned runtime folders:
            // if a release ships a default empty data/ template, ignore/exclude replacing user data.
            string targetRuntimeDir = _paths.GetRuntimeDirectory(release.TagName);
            Directory.CreateDirectory(_paths.RuntimesDirectory);
            Directory.CreateDirectory(_paths.DataDirectory);

            if (Directory.Exists(targetRuntimeDir))
            {
                Directory.Delete(targetRuntimeDir, recursive: true);
            }

            string contentRoot = ResolveExtractedContentRoot(extractDir);
            Directory.Move(contentRoot, targetRuntimeDir);

            Result activateResult = await _runtimeManager.ActivateTagAsync(release.TagName, cancellationToken).ConfigureAwait(false);
            if (activateResult.IsFailure)
            {
                return Result<string>.Failure(activateResult.Error!);
            }

            return Result<string>.Success(targetRuntimeDir);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result<string>.Failure("update.install_failed", ex.Message);
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
        }
    }

    private async Task<string?> ResolveExpectedSha256Async(
        LarpReleaseInfo release,
        ReleaseAssetInfo archiveAsset,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(archiveAsset.Sha256Digest))
        {
            return archiveAsset.Sha256Digest;
        }

        ReleaseAssetInfo? shaAsset = release.Assets.FirstOrDefault(a =>
            a.Name.Equals($"{archiveAsset.Name}.sha256", StringComparison.OrdinalIgnoreCase) ||
            a.Name.Equals("SHA256SUMS", StringComparison.OrdinalIgnoreCase));

        if (shaAsset is null)
        {
            return null;
        }

        Result<string> shaText = await _releaseClient.DownloadTextAsync(shaAsset.DownloadUrl, cancellationToken).ConfigureAwait(false);
        if (shaText.IsFailure)
        {
            return null;
        }

        Dictionary<string, string> parsed = GitHubReleaseClient.ExtractInlineDigests(shaText.Value);
        if (parsed.TryGetValue(archiveAsset.Name, out string? matched))
        {
            return matched;
        }

        string firstToken = shaText.Value.Trim().Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        return firstToken.Length == 64 ? firstToken : null;
    }

    internal static void ExtractZipSafely(string zipFilePath, string destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);
        string fullDestRoot = Path.GetFullPath(destinationDirectory);
        if (!fullDestRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            fullDestRoot += Path.DirectorySeparatorChar;
        }

        using ZipArchive archive = ZipFile.OpenRead(zipFilePath);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            string targetPath = Path.GetFullPath(Path.Combine(fullDestRoot, entry.FullName));
            if (!targetPath.StartsWith(fullDestRoot, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Blocked unsafe Zip-Slip entry: '{entry.FullName}'.");
            }

            string? parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            entry.ExtractToFile(targetPath, overwrite: true);
        }
    }

    private static string ResolveExtractedContentRoot(string extractDir)
    {
        string[] subDirs = Directory.GetDirectories(extractDir);
        string[] files = Directory.GetFiles(extractDir);
        return subDirs.Length == 1 && files.Length == 0 ? subDirs[0] : extractDir;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of staging directory.
        }
    }
}
