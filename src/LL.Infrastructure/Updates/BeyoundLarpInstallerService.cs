using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Updates;
using LL.Infrastructure.System;

namespace LL.Infrastructure.Updates;

/// <summary>
/// Downloads, SHA-256 verifies, installs (without touching LL v1 data/saves), and launches Beyound Larp.
/// </summary>
public sealed class BeyoundLarpInstallerService : ISuccessorInstallerService
{
    private readonly IGitHubReleaseClient _releaseClient;
    private readonly WorkspacePaths _paths;
    private readonly SelfUpdateRepositoryOptions _options;
    private readonly Func<string>? _installDirectoryOverride;

    public BeyoundLarpInstallerService(
        IGitHubReleaseClient releaseClient,
        WorkspacePaths paths,
        SelfUpdateRepositoryOptions? options = null,
        Func<string>? installDirectoryOverride = null)
    {
        ArgumentNullException.ThrowIfNull(releaseClient);
        ArgumentNullException.ThrowIfNull(paths);

        _releaseClient = releaseClient;
        _paths = paths;
        _options = options ?? new SelfUpdateRepositoryOptions();
        _installDirectoryOverride = installDirectoryOverride;
    }

    public string FallbackReleaseUrl => SuccessorReleaseSelector.DefaultReleaseUrl;

    public async Task<Result<SuccessorReleaseInfo>> FetchLatestReleaseAsync(
        CancellationToken cancellationToken = default)
    {
        Result<IReadOnlyList<LarpReleaseInfo>> releases = await _releaseClient
            .FetchReleasesAsync(_options.Owner, _options.Repository, cancellationToken)
            .ConfigureAwait(false);

        if (releases.IsFailure)
        {
            return Result<SuccessorReleaseInfo>.Failure(releases.Error!);
        }

        SuccessorReleaseInfo? selected = SuccessorReleaseSelector.SelectLatest(
            releases.Value,
            OperatingSystem.IsWindows());

        return selected is not null
            ? Result<SuccessorReleaseInfo>.Success(selected)
            : Result<SuccessorReleaseInfo>.Failure(
                "migration.release_not_found",
                "No compatible Beyound Larp release was found for this platform.");
    }

    public async Task<Result<SuccessorInstallOutcome>> DownloadAndInstallAsync(
        SuccessorReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);

        string safeTag = SanitizeTag(release.TagName);
        string assetFileName = Path.GetFileName(release.AssetName);
        if (string.IsNullOrWhiteSpace(assetFileName) ||
            !string.Equals(assetFileName, release.AssetName, StringComparison.Ordinal))
        {
            return Result<SuccessorInstallOutcome>.Failure(
                "migration.invalid_asset",
                $"Invalid asset filename '{release.AssetName}'.");
        }

        string stageRoot = Path.Combine(_paths.StagingDirectory, "beyound-larp", safeTag);
        string archivePath = Path.Combine(stageRoot, assetFileName);
        string unpackedDir = Path.Combine(stageRoot, "unpacked");

        try
        {
            if (Directory.Exists(stageRoot))
            {
                Directory.Delete(stageRoot, recursive: true);
            }

            Directory.CreateDirectory(stageRoot);

            Result downloadResult = await _releaseClient
                .DownloadFileAsync(release.DownloadUrl, archivePath, progress, cancellationToken)
                .ConfigureAwait(false);

            if (downloadResult.IsFailure)
            {
                return Result<SuccessorInstallOutcome>.Failure(downloadResult.Error!);
            }

            string? expectedSha = release.Sha256Digest;
            if (string.IsNullOrWhiteSpace(expectedSha) && !string.IsNullOrWhiteSpace(release.ChecksumsUrl))
            {
                Result<string> sumsResult = await _releaseClient
                    .DownloadTextAsync(release.ChecksumsUrl, cancellationToken)
                    .ConfigureAwait(false);

                if (sumsResult.IsSuccess)
                {
                    expectedSha = SuccessorReleaseSelector.ParseSha256Sums(sumsResult.Value, assetFileName);
                }
            }

            if (string.IsNullOrWhiteSpace(expectedSha))
            {
                TryDeleteFile(archivePath);
                return Result<SuccessorInstallOutcome>.Failure(
                    "migration.checksum_missing",
                    $"Release '{release.TagName}' has no SHA-256 checksum for '{assetFileName}'.");
            }

            Result verifyResult = await Sha256Verifier
                .VerifyFileAsync(archivePath, expectedSha, cancellationToken)
                .ConfigureAwait(false);

            if (verifyResult.IsFailure)
            {
                TryDeleteFile(archivePath);
                return Result<SuccessorInstallOutcome>.Failure(verifyResult.Error!);
            }

            if (assetFileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                LarpUpdateService.ExtractZipSafely(archivePath, unpackedDir);
            }
            else if (assetFileName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
            {
                ExtractTarGzSafely(archivePath, unpackedDir);
            }
            else
            {
                return Result<SuccessorInstallOutcome>.Failure(
                    "migration.unsupported_archive",
                    $"Unsupported archive format '{assetFileName}'.");
            }

            string installDir = ResolveInstallDirectory();
            Directory.CreateDirectory(installDir);
            CopyDirectoryRecursive(unpackedDir, installDir);

            string exeName = OperatingSystem.IsWindows() ? "beyound-larp.exe" : "beyound-larp";
            string exePath = Path.Combine(installDir, exeName);
            if (!File.Exists(exePath))
            {
                return Result<SuccessorInstallOutcome>.Failure(
                    "migration.executable_missing",
                    $"Expected executable '{exeName}' was not found inside '{installDir}'.");
            }

            EnsureExecutablePermission(exePath);

            return Result<SuccessorInstallOutcome>.Success(
                new SuccessorInstallOutcome(installDir, exePath, release.TagName, expectedSha));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result<SuccessorInstallOutcome>.Failure("migration.install_failed", ex.Message);
        }
    }

    public Result LaunchInstalled(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            return Result.Failure(
                "migration.executable_missing",
                $"Beyound Larp executable not found at '{executablePath}'.");
        }

        try
        {
            string? workDir = Path.GetDirectoryName(executablePath);
            using Process? started = Process.Start(new ProcessStartInfo
            {
                FileName = executablePath,
                WorkingDirectory = string.IsNullOrWhiteSpace(workDir) ? Environment.CurrentDirectory : workDir,
                UseShellExecute = OperatingSystem.IsWindows()
            });

            return started is not null
                ? Result.Success()
                : Result.Failure("migration.launch_failed", "Could not start Beyound Larp.");
        }
        catch (Exception ex)
        {
            return Result.Failure("migration.launch_failed", ex.Message);
        }
    }

    private string ResolveInstallDirectory()
    {
        if (_installDirectoryOverride is not null)
        {
            return _installDirectoryOverride();
        }

        if (OperatingSystem.IsWindows())
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "BeyoundLarp", "app");
        }

        string? xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (!string.IsNullOrWhiteSpace(xdg))
        {
            return Path.Combine(xdg, "beyound-larp", "app");
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".local", "share", "beyound-larp", "app");
    }

    private static void ExtractTarGzSafely(string archivePath, string destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);
        string destFull = Path.GetFullPath(destinationDirectory);
        if (!destFull.EndsWith(Path.DirectorySeparatorChar))
        {
            destFull += Path.DirectorySeparatorChar;
        }

        using FileStream fs = File.OpenRead(archivePath);
        using GZipStream gz = new(fs, CompressionMode.Decompress);
        using TarReader reader = new(gz);

        while (reader.GetNextEntry() is { } entry)
        {
            string rawName = entry.Name.Replace('\\', '/');
            while (rawName.StartsWith("./", StringComparison.Ordinal))
            {
                rawName = rawName[2..];
            }

            if (string.IsNullOrWhiteSpace(rawName) || rawName == ".")
            {
                continue;
            }

            if (rawName.StartsWith('/') || rawName.Contains("..", StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Unsafe tar entry path '{entry.Name}'.");
            }

            string targetPath = Path.GetFullPath(Path.Combine(destFull, rawName));
            if (!targetPath.StartsWith(destFull, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Tar entry '{entry.Name}' escapes extraction directory.");
            }

            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(targetPath);
                continue;
            }

            if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
            {
                string? parent = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrWhiteSpace(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                entry.ExtractToFile(targetPath, overwrite: true);
                EnsureExecutableIfFlagged(targetPath, entry.Mode);
            }
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        foreach (string dir in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(sourceDir, dir);
            Directory.CreateDirectory(Path.Combine(destDir, rel));
        }

        foreach (string file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(sourceDir, file);
            string target = Path.Combine(destDir, rel);
            string? parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrWhiteSpace(parent))
            {
                Directory.CreateDirectory(parent);
            }

            File.Copy(file, target, overwrite: true);
        }
    }

    private static void EnsureExecutablePermission(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

#pragma warning disable CA1416
        UnixFileMode current = File.GetUnixFileMode(path);
        File.SetUnixFileMode(path, current | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
#pragma warning restore CA1416
    }

    private static void EnsureExecutableIfFlagged(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        if ((mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0)
        {
            EnsureExecutablePermission(path);
        }
    }

    private static string SanitizeTag(string tag)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string cleaned = new(tag.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "latest" : cleaned;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of rejected staging archive.
        }
    }
}
