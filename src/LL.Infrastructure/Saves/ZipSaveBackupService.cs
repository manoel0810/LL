using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using LL.Core.Common;
using LL.Core.Saves;
using LL.Infrastructure.System;

namespace LL.Infrastructure.Saves;

/// <summary>
/// Stores save backups as zip files in <c>backups/saves/</c> of the LL workspace, each with a small JSON manifest.
/// Restores extract to a sibling staging folder first, so a broken archive never touches the current saves.
/// </summary>
public sealed class ZipSaveBackupService : ISaveBackupService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly WorkspacePaths _paths;
    private readonly TimeProvider _timeProvider;

    public ZipSaveBackupService(WorkspacePaths paths, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Task<Result<IReadOnlyList<SaveBackupInfo>>> ListAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (!Directory.Exists(_paths.SaveBackupsDirectory))
            {
                return Task.FromResult(Result<IReadOnlyList<SaveBackupInfo>>.Success([]));
            }

            List<SaveBackupInfo> backups = [];
            foreach (string file in Directory.EnumerateFiles(_paths.SaveBackupsDirectory, "*.zip", SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (TryReadInfo(file) is { } info)
                {
                    backups.Add(info);
                }
            }

            IReadOnlyList<SaveBackupInfo> ordered = [.. backups.OrderByDescending(static b => b.CreatedAt)];
            return Task.FromResult(Result<IReadOnlyList<SaveBackupInfo>>.Success(ordered));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Task.FromResult(Result<IReadOnlyList<SaveBackupInfo>>.Failure("backup.list_failed", ex.Message));
        }
    }

    public async Task<Result<SaveBackupInfo>> CreateAsync(
        string dataDirectory,
        string installationName,
        SaveBackupKind kind,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory) || !Directory.Exists(dataDirectory))
        {
            return Result<SaveBackupInfo>.Failure("backup.nothing_to_save", $"Data folder '{dataDirectory}' does not exist.");
        }

        string root = Path.GetFullPath(dataDirectory);
        List<(string FullPath, string EntryName)> files = [.. Directory
            .EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => (FullPath: f, EntryName: Path.GetRelativePath(root, f).Replace('\\', '/')))
            .Where(static f => SaveBackupPolicy.ShouldInclude(f.EntryName))];
        if (files.Count == 0)
        {
            return Result<SaveBackupInfo>.Failure("backup.nothing_to_save", $"No saves were found in '{root}'.");
        }

        DateTimeOffset createdAt = _timeProvider.GetUtcNow();
        Directory.CreateDirectory(_paths.SaveBackupsDirectory);
        string fileName = string.Create(
            CultureInfo.InvariantCulture,
            $"saves-{SaveBackupPolicy.ToFileLabel(installationName)}-{createdAt.ToLocalTime():yyyyMMdd-HHmmss}{(kind == SaveBackupKind.BeforeRestore ? "-auto" : string.Empty)}.zip");
        string target = UniquePath(Path.Combine(_paths.SaveBackupsDirectory, fileName));
        string temp = $"{target}.{Guid.NewGuid():N}.tmp";

        try
        {
            await using (FileStream stream = new(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            using (ZipArchive zip = new(stream, ZipArchiveMode.Create))
            {
                foreach ((string fullPath, string entryName) in files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
                    entry.LastWriteTime = File.GetLastWriteTime(fullPath);
                    await using Stream entryStream = entry.Open();
                    await using FileStream source = new(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, useAsync: true);
                    await source.CopyToAsync(entryStream, cancellationToken).ConfigureAwait(false);
                }

                BackupManifest manifest = new(installationName, createdAt, kind, root, files.Count);
                await using Stream manifestStream = zip.CreateEntry(SaveBackupPolicy.ManifestEntryName).Open();
                await JsonSerializer.SerializeAsync(manifestStream, manifest, JsonOptions, cancellationToken).ConfigureAwait(false);
            }

            File.Move(temp, target);
            return Result<SaveBackupInfo>.Success(new SaveBackupInfo(
                target, installationName, createdAt, kind, files.Count, new FileInfo(target).Length));
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(temp);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteFile(temp);
            return Result<SaveBackupInfo>.Failure("backup.create_failed", ex.Message);
        }
    }

    public async Task<Result> RestoreAsync(string backupFilePath, string dataDirectory, CancellationToken cancellationToken = default)
    {
        if (!IsManagedBackupFile(backupFilePath) || !File.Exists(backupFilePath))
        {
            return Result.Failure("backup.not_found", $"Backup '{backupFilePath}' was not found.");
        }

        if (string.IsNullOrWhiteSpace(dataDirectory))
        {
            return Result.Failure("backup.restore_failed", "Data folder cannot be empty.");
        }

        string dataRoot = Path.GetFullPath(dataDirectory);
        string parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(dataRoot)) ?? dataRoot;
        string staging = Path.Combine(parent, $".ll-restore-{Guid.NewGuid():N}");

        try
        {
            // 1. Extract everything to a staging folder on the same volume; any bad entry aborts before saves change.
            string stagingRoot = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
            using (ZipArchive zip = ZipFile.OpenRead(backupFilePath))
            {
                if (zip.GetEntry(SaveBackupPolicy.ManifestEntryName) is null)
                {
                    return Result.Failure("backup.invalid", "The archive is not an LL save backup.");
                }

                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (entry.FullName == SaveBackupPolicy.ManifestEntryName || entry.FullName.EndsWith('/'))
                    {
                        continue;
                    }

                    if (!SaveBackupPolicy.ShouldInclude(entry.FullName))
                    {
                        return Result.Failure("backup.invalid", $"Unexpected entry '{entry.FullName}' in backup.");
                    }

                    string destination = Path.GetFullPath(Path.Combine(staging, entry.FullName));
                    if (!destination.StartsWith(stagingRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        return Result.Failure("backup.invalid", $"Entry '{entry.FullName}' escapes the data folder.");
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    await using Stream input = entry.Open();
                    await using FileStream output = new(destination, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
                    await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                }
            }

            // 2. Swap: remove the current title folders (shader cache stays) and move the restored ones in.
            Directory.CreateDirectory(dataRoot);
            foreach (string folder in Directory.EnumerateDirectories(dataRoot))
            {
                if (SaveBackupPolicy.IsReplaceableRootFolder(Path.GetFileName(folder)))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }

            if (Directory.Exists(staging))
            {
                foreach (string folder in Directory.EnumerateDirectories(staging))
                {
                    Directory.Move(folder, Path.Combine(dataRoot, Path.GetFileName(folder)));
                }
            }

            return Result.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return Result.Failure("backup.restore_failed", ex.Message);
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                try
                {
                    Directory.Delete(staging, recursive: true);
                }
                catch (IOException)
                {
                    // Leftover staging folder is harmless; it is hidden-prefixed and never read.
                }
            }
        }
    }

    public Task<Result> DeleteAsync(string backupFilePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsManagedBackupFile(backupFilePath))
        {
            return Task.FromResult(Result.Failure("backup.not_found", $"Backup '{backupFilePath}' was not found."));
        }

        try
        {
            File.Delete(backupFilePath);
            return Task.FromResult(Result.Success());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(Result.Failure("backup.delete_failed", ex.Message));
        }
    }

    /// <summary>Only zips directly inside <c>backups/saves/</c> may be restored or deleted.</summary>
    private bool IsManagedBackupFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? string.Empty;
        return string.Equals(
            Path.TrimEndingDirectorySeparator(folder),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(_paths.SaveBackupsDirectory)),
            StringComparison.OrdinalIgnoreCase);
    }

    private static SaveBackupInfo? TryReadInfo(string file)
    {
        try
        {
            using ZipArchive zip = ZipFile.OpenRead(file);
            if (zip.GetEntry(SaveBackupPolicy.ManifestEntryName) is not { } manifestEntry)
            {
                return null;
            }

            using Stream stream = manifestEntry.Open();
            BackupManifest? manifest = JsonSerializer.Deserialize<BackupManifest>(stream, JsonOptions);
            return manifest is null
                ? null
                : new SaveBackupInfo(file, manifest.InstallationName, manifest.CreatedAt, manifest.Kind, manifest.FileCount, new FileInfo(file).Length);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            return null; // Not a readable LL backup; ignore it.
        }
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        string dir = Path.GetDirectoryName(path)!;
        string name = Path.GetFileNameWithoutExtension(path);
        for (int i = 2; ; i++)
        {
            string candidate = Path.Combine(dir, $"{name}-{i}.zip");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Best effort cleanup of a temp file.
        }
    }

    private sealed record BackupManifest(
        string InstallationName,
        DateTimeOffset CreatedAt,
        SaveBackupKind Kind,
        string SourceDataDirectory,
        int FileCount);
}
