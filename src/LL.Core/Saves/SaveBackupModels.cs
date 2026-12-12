using LL.Core.Common;

namespace LL.Core.Saves;

public enum SaveBackupKind
{
    /// <summary>Created by the user.</summary>
    Manual = 0,

    /// <summary>Created automatically right before a restore replaced the saves.</summary>
    BeforeRestore = 1,

    /// <summary>Created automatically right before LL was reset to a clean install.</summary>
    BeforeReset = 2
}

/// <summary>One save backup archive (a zip of the game's <c>data/&lt;TitleId&gt;/</c> folders).</summary>
public sealed record SaveBackupInfo(
    string FilePath,
    string InstallationName,
    DateTimeOffset CreatedAt,
    SaveBackupKind Kind,
    int FileCount,
    long SizeBytes);

/// <summary>Backs up and restores the game saves kept by larp under <c>LARP_DATA_DIR</c>.</summary>
public interface ISaveBackupService
{
    /// <summary>All backups, newest first.</summary>
    public Task<Result<IReadOnlyList<SaveBackupInfo>>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Zips the save folders of <paramref name="dataDirectory"/>; fails with <c>backup.nothing_to_save</c> when there are none.</summary>
    public Task<Result<SaveBackupInfo>> CreateAsync(
        string dataDirectory,
        string installationName,
        SaveBackupKind kind,
        CancellationToken cancellationToken = default);

    /// <summary>Replaces the save folders of <paramref name="dataDirectory"/> with the backup's (shader cache is kept).</summary>
    public Task<Result> RestoreAsync(string backupFilePath, string dataDirectory, CancellationToken cancellationToken = default);

    public Task<Result> DeleteAsync(string backupFilePath, CancellationToken cancellationToken = default);
}

/// <summary>
/// What a save backup contains. larp keeps each title's state in <c>data/&lt;TitleId&gt;/</c>
/// (<c>saves/</c>, <c>storage/</c>, <c>settings.ini</c>); <c>data/cache/</c> (shader cache) and
/// <c>&lt;TitleId&gt;/temp/</c> (telemetry scratch) are rebuildable and left out, as are loose files at the data root.
/// </summary>
public static class SaveBackupPolicy
{
    public const string ManifestEntryName = "ll-save-backup.json";

    private static readonly string[] ExcludedRootFolders = ["cache"];
    private static readonly string[] ExcludedTitleFolders = ["temp"];

    /// <summary>Is a path relative to the data directory (any separator) part of a save backup?</summary>
    public static bool ShouldInclude(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        string[] segments = relativePath.Split(['/', '\\'],StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2 || segments.Any(static s => s is "." or ".."))
        {
            return false;
        }

        if (ExcludedRootFolders.Contains(segments[0], StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        return segments.Length < 3 || !ExcludedTitleFolders.Contains(segments[1], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Top-level data folders that a restore replaces.</summary>
    public static bool IsReplaceableRootFolder(string folderName) =>
        !string.IsNullOrWhiteSpace(folderName) &&
        !ExcludedRootFolders.Contains(folderName, StringComparer.OrdinalIgnoreCase);

    /// <summary>File-name safe label: letters, digits, '-', '_' and '.', at most 40 chars.</summary>
    public static string ToFileLabel(string installationName)
    {
        string cleaned = new([.. (installationName ?? string.Empty)
            .Select(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-')]);
        cleaned = cleaned.Trim('-', '.');
        if (cleaned.Length > 40)
        {
            cleaned = cleaned[..40];
        }

        return cleaned.Length == 0 ? "larp" : cleaned;
    }
}
