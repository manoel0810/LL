using System.Runtime.InteropServices;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Updates;
using LL.Infrastructure.System;

namespace LL.Infrastructure.Updates;

public sealed record SelfUpdateRepositoryOptions(string Owner = "manoel0810", string Repository = "LL");

/// <summary>
/// Checks GitHub Releases for LL updates, matches the host OS/architecture asset,
/// verifies SHA-256 checksums, and stages an atomic self-update package.
/// </summary>
public sealed class SelfUpdateService : ISelfUpdateService
{
    private readonly IGitHubReleaseClient _releaseClient;
    private readonly WorkspacePaths _paths;
    private readonly SelfUpdateRepositoryOptions _options;

    public SelfUpdateService(
        IGitHubReleaseClient releaseClient,
        WorkspacePaths paths,
        SelfUpdateRepositoryOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(releaseClient);
        ArgumentNullException.ThrowIfNull(paths);

        _releaseClient = releaseClient;
        _paths = paths;
        _options = options ?? new SelfUpdateRepositoryOptions();
    }

    public async Task<Result<LarpReleaseInfo?>> CheckForUpdateAsync(
        Version currentVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(currentVersion);

        Result<IReadOnlyList<LarpReleaseInfo>> releasesResult = await _releaseClient
            .FetchReleasesAsync(_options.Owner, _options.Repository, cancellationToken)
            .ConfigureAwait(false);

        if (releasesResult.IsFailure)
        {
            return Result<LarpReleaseInfo?>.Failure(releasesResult.Error!);
        }

        foreach (LarpReleaseInfo release in releasesResult.Value)
        {
            if (release.IsPrerelease)
            {
                continue;
            }

            if (TryParseReleaseVersion(release.TagName, out Version? candidate) && candidate > currentVersion)
            {
                return Result<LarpReleaseInfo?>.Success(release);
            }
        }

        return Result<LarpReleaseInfo?>.Success(null);
    }

    public async Task<Result> ApplyUpdateAsync(
        LarpReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);

        string ridToken = ResolveCurrentRidToken();
        ReleaseAssetInfo? asset = MatchPlatformAsset(release.Assets, ridToken);

        if (asset is null)
        {
            return Result.Failure(
                "self_update.asset_not_found",
                $"No release package found for platform '{ridToken}' in release '{release.TagName}'.");
        }

        string stageRoot = Path.Combine(_paths.SelfUpdateStagingDirectory, release.TagName);
        string packagePath = Path.Combine(stageRoot, asset.Name);
        string unpackedDir = Path.Combine(stageRoot, "unpacked");

        try
        {
            Directory.CreateDirectory(stageRoot);

            Result downloadResult = await _releaseClient.DownloadFileAsync(
                asset.DownloadUrl,
                packagePath,
                progress,
                cancellationToken).ConfigureAwait(false);

            if (downloadResult.IsFailure)
            {
                return downloadResult;
            }

            string? expectedSha = asset.Sha256Digest;
            if (string.IsNullOrWhiteSpace(expectedSha))
            {
                ReleaseAssetInfo? shaAsset = release.Assets.FirstOrDefault(a =>
                    a.Name.Equals($"{asset.Name}.sha256", StringComparison.OrdinalIgnoreCase));
                if (shaAsset is not null)
                {
                    Result<string> shaRes = await _releaseClient.DownloadTextAsync(shaAsset.DownloadUrl, cancellationToken).ConfigureAwait(false);
                    if (shaRes.IsSuccess)
                    {
                        expectedSha = shaRes.Value.Trim().Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(expectedSha))
            {
                Result verify = await Sha256Verifier.VerifyFileAsync(packagePath, expectedSha, cancellationToken).ConfigureAwait(false);
                if (verify.IsFailure)
                {
                    return verify;
                }
            }

            if (asset.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                LarpUpdateService.ExtractZipSafely(packagePath, unpackedDir);
            }

            return Result.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result.Failure("self_update.stage_failed", ex.Message);
        }
    }

    public static ReleaseAssetInfo? MatchPlatformAsset(IReadOnlyList<ReleaseAssetInfo> assets, string ridToken)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentException.ThrowIfNullOrWhiteSpace(ridToken);

        return assets.FirstOrDefault(a =>
            a.Name.Contains(ridToken, StringComparison.OrdinalIgnoreCase) &&
            !a.Name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase));
    }

    public static string ResolveCurrentRidToken()
    {
        string os = OperatingSystem.IsWindows()
            ? "win"
            : OperatingSystem.IsMacOS()
                ? "osx"
                : "linux";

        string arch = RuntimeInformation.OSArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            _ => "x64"
        };

        return $"{os}-{arch}";
    }

    public static bool TryParseReleaseVersion(string? tagName, out Version? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(tagName))
        {
            return false;
        }

        string cleaned = tagName.Trim().TrimStart('v', 'V');
        int dashIndex = cleaned.IndexOf('-');
        if (dashIndex > 0)
        {
            cleaned = cleaned[..dashIndex];
        }

        return Version.TryParse(cleaned, out version);
    }
}
