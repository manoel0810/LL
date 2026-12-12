using System.Diagnostics;
using System.Globalization;
using System.Text;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Maintenance;
using LL.Core.Saves;
using LL.Infrastructure.System;

namespace LL.Infrastructure.Maintenance;

/// <summary>File side of <see cref="IWorkspaceResetService"/> and of the reset carried out at the next start.</summary>
public sealed class WorkspaceResetService : IWorkspaceResetService
{
    private readonly WorkspacePaths _paths;
    private readonly ISaveBackupService _backups;

    public WorkspaceResetService(WorkspacePaths paths, ISaveBackupService backups)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(backups);
        _paths = paths;
        _backups = backups;
    }

    private static string MarkerPath(WorkspacePaths paths) => Path.Combine(paths.WorkspaceDirectory, WorkspaceReset.MarkerFileName);

    public async Task<Result> RequestAsync(CancellationToken cancellationToken = default)
    {
        // The saves stay where they are, but a copy goes to backups/ first, whatever happens next.
        if (Directory.Exists(_paths.DataDirectory))
        {
            Result<SaveBackupInfo> backup = await _backups
                .CreateAsync(_paths.DataDirectory, "reset", SaveBackupKind.BeforeReset, cancellationToken)
                .ConfigureAwait(false);
            if (backup.IsFailure && backup.Error?.Code != "backup.nothing_to_save")
            {
                return Result.Failure(backup.Error!);
            }
        }

        try
        {
            Directory.CreateDirectory(_paths.WorkspaceDirectory);
            string marker = MarkerPath(_paths);
            string temp = $"{marker}.{Guid.NewGuid():N}.tmp";
            await File.WriteAllTextAsync(
                temp,
                WorkspaceReset.Serialize(new WorkspaceResetRequest(Environment.ProcessId, DateTimeOffset.UtcNow)),
                cancellationToken).ConfigureAwait(false);
            File.Move(temp, marker, overwrite: true);
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Failure("reset.request_failed", ex.Message);
        }
    }

    public Result StartNewInstance()
    {
        string? processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath))
        {
            return Result.Failure("reset.unknown_executable", "Could not resolve the running LL executable.");
        }

        try
        {
            using Process? started = Process.Start(new ProcessStartInfo(processPath)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(processPath) ?? Environment.CurrentDirectory
            });
            return started is null
                ? Result.Failure("reset.restart_failed", "Could not start LL again.")
                : Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or global::System.ComponentModel.Win32Exception)
        {
            return Result.Failure("reset.restart_failed", ex.Message);
        }
    }

    /// <summary>
    /// At start, before anything opens a workspace file: carries out a pending reset (after the LL that asked for it
    /// has exited) and writes <c>logs/reset.log</c>. Returns null when no reset was pending. The marker goes even
    /// when something could not be removed, so LL never resets in a loop.
    /// </summary>
    public static WorkspaceResetOutcome? RunPending(WorkspacePaths paths, TimeSpan waitForPrevious)
    {
        ArgumentNullException.ThrowIfNull(paths);
        string marker = MarkerPath(paths);
        if (!File.Exists(marker))
        {
            return null;
        }

        Result<WorkspaceResetRequest> request = WorkspaceReset.Deserialize(TryRead(marker));
        if (request.IsSuccess && request.Value.ProcessId != Environment.ProcessId)
        {
            WaitForExit(request.Value.ProcessId, waitForPrevious);
        }

        string root = Path.GetFullPath(paths.WorkspaceDirectory);
        if (!IsSafeToClean(root, paths.AppBaseDirectory))
        {
            TryDelete(marker, isDirectory: false);
            WriteReport(paths, 0, ["(refused: the workspace is a drive root or holds LL itself)"]);
            return new WorkspaceResetOutcome(0, [root]);
        }

        int removed = 0;
        List<string> notRemoved = [];
        foreach (string entry in SafeEntries(root))
        {
            if (string.Equals(Path.GetFileName(entry), WorkspaceReset.MarkerFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Clean(root, entry, ref removed, notRemoved);
        }

        TryDelete(marker, isDirectory: false);
        WriteReport(paths, removed, notRemoved);
        return new WorkspaceResetOutcome(removed, notRemoved);
    }

    /// <summary>Never clean a drive root, or a folder that holds LL's own files.</summary>
    private static bool IsSafeToClean(string root, string appBaseDirectory)
    {
        string trimmed = Path.TrimEndingDirectorySeparator(root);
        if (string.IsNullOrEmpty(trimmed) || Path.GetPathRoot(root) is { } driveRoot
            && string.Equals(Path.TrimEndingDirectorySeparator(driveRoot), trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string app = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appBaseDirectory));
        return !app.Equals(trimmed, StringComparison.OrdinalIgnoreCase)
            && !app.StartsWith(trimmed + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Removes <paramref name="path"/> unless it is kept; a folder that leads to kept things is cleaned inside.</summary>
    private static bool Clean(string root, string path, ref int removed, List<string> notRemoved)
    {
        string relative = Path.GetRelativePath(root, path);
        bool isDirectory = Directory.Exists(path);
        bool isLink = IsLink(path);
        ResetDecision decision = isLink ? ResetDecision.Remove : WorkspaceReset.Decide(relative);

        if (decision == ResetDecision.Keep)
        {
            return true;
        }

        if (decision == ResetDecision.Descend && isDirectory)
        {
            bool keptInside = false;
            foreach (string child in SafeEntries(path))
            {
                keptInside |= Clean(root, child, ref removed, notRemoved);
            }

            if (keptInside)
            {
                return true;
            }
        }

        // A link (junction or symlink) is removed as itself: what it points to, maybe outside, is never followed.
        if (isDirectory && !isLink)
        {
            foreach (string child in SafeEntries(path))
            {
                Clean(root, child, ref removed, notRemoved);
            }
        }

        if (TryDelete(path, isDirectory))
        {
            removed++;
            return false;
        }

        notRemoved.Add(relative);
        return Directory.Exists(path) || File.Exists(path);
    }

    private static IEnumerable<string> SafeEntries(string directory)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(directory).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool IsLink(string path)
    {
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryDelete(string path, bool isDirectory)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (isDirectory)
                {
                    if (Directory.Exists(path))
                    {
                        Directory.Delete(path, recursive: false); // emptied above; a link goes as itself
                    }
                }
                else if (File.Exists(path))
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path);
                }

                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100 * (attempt + 1));
            }
        }

        return false;
    }

    private static void WaitForExit(int processId, TimeSpan timeout)
    {
        try
        {
            using Process previous = Process.GetProcessById(processId);
            previous.WaitForExit(timeout);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or global::System.ComponentModel.Win32Exception)
        {
            // Already gone.
        }
    }

    private static void WriteReport(WorkspacePaths paths, int removed, List<string> notRemoved)
    {
        try
        {
            Directory.CreateDirectory(paths.LogsDirectory);
            StringBuilder text = new();
            text.AppendLine(CultureInfo.InvariantCulture, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} LL reset: {removed} item(s) removed; saves and backups kept.");
            foreach (string path in notRemoved)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"not removed (in use?): {path}");
            }

            File.WriteAllText(Path.Combine(paths.LogsDirectory, WorkspaceReset.ReportFileName), text.ToString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The report is best effort.
        }
    }

    private static string? TryRead(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
