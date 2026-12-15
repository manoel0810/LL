using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Security;
using LL.Infrastructure.System;

namespace LL.Infrastructure.Security;

/// <summary>
/// Loads the expected game-file SHA-256 manifest and verifies every file in the user's BYOF game folder.
/// </summary>
public sealed class GameIntegrityService : IGameIntegrityService
{
    private readonly WorkspacePaths _paths;
    private readonly IFileHasher _fileHasher;

    public GameIntegrityService(WorkspacePaths paths, IFileHasher fileHasher)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(fileHasher);
        _paths = paths;
        _fileHasher = fileHasher;
    }

    public async Task<Result<GameIntegrityManifest>> LoadManifestAsync(CancellationToken cancellationToken = default)
    {
        string? manifestPath = ResolveManifestPath();
        if (manifestPath is null)
        {
            return Result<GameIntegrityManifest>.Failure(
                "game_integrity.manifest_not_found",
                "Could not locate game-integrity-manifest.json.");
        }

        try
        {
            string json = await File.ReadAllTextAsync(manifestPath, cancellationToken).ConfigureAwait(false);
            return GameIntegrityManifestParser.Parse(json);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result<GameIntegrityManifest>.Failure("game_integrity.manifest_read_failed", ex.Message);
        }
    }

    public async Task<Result<GameIntegrityReport>> VerifyAsync(
        string gamePath,
        IProgress<GameIntegrityProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(gamePath))
        {
            return Result<GameIntegrityReport>.Failure("game_integrity.missing_game_dir", "Game directory path cannot be empty.");
        }

        string? gameDirectory = ResolveGameDirectory(gamePath);
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return Result<GameIntegrityReport>.Failure(
                "game_integrity.game_dir_not_found",
                $"Game directory '{gameDirectory ?? gamePath}' was not found.");
        }

        Result<GameIntegrityManifest> manifestResult = await LoadManifestAsync(cancellationToken).ConfigureAwait(false);
        if (manifestResult.IsFailure)
        {
            return Result<GameIntegrityReport>.Failure(manifestResult.Error!);
        }

        GameIntegrityManifest manifest = manifestResult.Value;
        string fullRoot = Path.GetFullPath(gameDirectory);
        if (!fullRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            fullRoot += Path.DirectorySeparatorChar;
        }

        List<GameFileMismatch> mismatches = [];
        int verifiedCount = 0;
        long completedBytes = 0;
        long totalBytes = manifest.TotalSizeBytes;

        for (int i = 0; i < manifest.Files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            GameManifestEntry entry = manifest.Files[i];
            progress?.Report(new GameIntegrityProgress(i, manifest.Files.Count, completedBytes, totalBytes, entry.RelativePath));

            string nativeRelative = entry.RelativePath.Replace('/', Path.DirectorySeparatorChar);
            string fullTarget = Path.GetFullPath(Path.Combine(fullRoot, nativeRelative));
            if (!fullTarget.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                mismatches.Add(new GameFileMismatch(entry.RelativePath, GameFileIssueKind.Unreadable, entry.SizeBytes, null, entry.Sha256, null));
                completedBytes += Math.Max(0, entry.SizeBytes);
                continue;
            }

            if (!File.Exists(fullTarget))
            {
                mismatches.Add(new GameFileMismatch(entry.RelativePath, GameFileIssueKind.Missing, entry.SizeBytes, null, entry.Sha256, null));
                completedBytes += Math.Max(0, entry.SizeBytes);
                continue;
            }

            long actualSize;
            try
            {
                actualSize = new FileInfo(fullTarget).Length;
            }
            catch
            {
                mismatches.Add(new GameFileMismatch(entry.RelativePath, GameFileIssueKind.Unreadable, entry.SizeBytes, null, entry.Sha256, null));
                completedBytes += Math.Max(0, entry.SizeBytes);
                continue;
            }

            if (actualSize != entry.SizeBytes)
            {
                mismatches.Add(new GameFileMismatch(entry.RelativePath, GameFileIssueKind.SizeMismatch, entry.SizeBytes, actualSize, entry.Sha256, null));
                completedBytes += Math.Max(0, entry.SizeBytes);
                continue;
            }

            Result<string> hashResult = await _fileHasher.ComputeSha256Async(fullTarget, cancellationToken).ConfigureAwait(false);
            if (hashResult.IsFailure)
            {
                mismatches.Add(new GameFileMismatch(entry.RelativePath, GameFileIssueKind.Unreadable, entry.SizeBytes, actualSize, entry.Sha256, null));
            }
            else if (!string.Equals(hashResult.Value, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                mismatches.Add(new GameFileMismatch(entry.RelativePath, GameFileIssueKind.HashMismatch, entry.SizeBytes, actualSize, entry.Sha256, hashResult.Value));
            }
            else
            {
                verifiedCount++;
            }

            completedBytes += Math.Max(0, entry.SizeBytes);
        }

        progress?.Report(new GameIntegrityProgress(manifest.Files.Count, manifest.Files.Count, totalBytes, totalBytes, string.Empty));

        return Result<GameIntegrityReport>.Success(new GameIntegrityReport(
            DateTimeOffset.UtcNow,
            gameDirectory,
            manifest.Files.Count,
            verifiedCount,
            mismatches));
    }

    private string? ResolveManifestPath()
    {
        if (File.Exists(_paths.UserGameIntegrityManifestFilePath))
        {
            return _paths.UserGameIntegrityManifestFilePath;
        }

        return File.Exists(_paths.BundledGameIntegrityManifestFilePath)
            ? _paths.BundledGameIntegrityManifestFilePath
            : null;
    }

    private static string? ResolveGameDirectory(string gamePath)
    {
        string trimmed = gamePath.Trim().Trim('"').Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(trimmed)
            : trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
