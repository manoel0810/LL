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

    /// <summary>Whether a reset waits for this start.</summary>
    public static bool IsPending(WorkspacePaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return File.Exists(MarkerPath(paths));
    }

    /// <summary>
    /// At start, before anything opens a workspace file: carries out a pending reset (after the LL that asked for it
    /// has exited) and writes <c>logs/reset.log</c>. Returns null when no reset was pending.
    /// <para>
    /// What goes is first moved into <see cref="WorkspaceReset.TrashFolderName"/> (one rename per folder, instant),
    /// then the trash is emptied with progress. The marker stays until the end, so a reset cut short (power, Task
    /// Manager) finishes at the next start; it goes even when something could not be removed, so LL never loops.
    /// </para>
    /// </summary>
    public static WorkspaceResetOutcome? RunPending(
        WorkspacePaths paths,
        TimeSpan waitForPrevious,
        IProgress<WorkspaceResetProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        string marker = MarkerPath(paths);
        if (!File.Exists(marker))
        {
            return null;
        }

        progress?.Report(new WorkspaceResetProgress(WorkspaceResetPhase.WaitingForPrevious, 0, 0));
        Result<WorkspaceResetRequest> request = WorkspaceReset.Deserialize(TryRead(marker));
        if (request.IsSuccess && request.Value.ProcessId != Environment.ProcessId)
        {
            WaitForExit(request.Value.ProcessId, waitForPrevious);
        }

        string root = Path.GetFullPath(paths.WorkspaceDirectory);
        if (!IsSafeToClean(root, paths.AppBaseDirectory))
        {
            TryDeleteFile(marker);
            WriteReport(paths, 0, ["(refused: the workspace is a drive root or holds LL itself)"]);
            return new WorkspaceResetOutcome(0, [root]);
        }

        // 1. Find what goes (only data/ and data-runtimes/ are looked into) and move it into the trash.
        progress?.Report(new WorkspaceResetProgress(WorkspaceResetPhase.Preparing, 0, 0));
        string trash = Path.Combine(root, WorkspaceReset.TrashFolderName);
        List<string> leftInPlace = [];
        List<string> doomed = [];
        Collect(root, root, doomed);
        foreach (string path in doomed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryMoveToTrash(path, trash))
            {
                leftInPlace.Add(path); // something holds a file inside: delete it where it is
            }
        }

        // 2. Count, then delete the trash and whatever could not be moved.
        List<string> targets = [.. leftInPlace];
        if (Directory.Exists(trash))
        {
            targets.Add(trash);
        }

        int total = targets.Sum(CountEntries);
        Remover remover = new(root, total, progress);
        foreach (string target in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            remover.Remove(target);
        }

        remover.RetryFailed();
        progress?.Report(new WorkspaceResetProgress(WorkspaceResetPhase.Done, total, total));
        TryDeleteFile(marker);
        WriteReport(paths, remover.Removed, remover.Failed);
        return new WorkspaceResetOutcome(remover.Removed, remover.Failed);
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

    /// <summary>The outermost paths that go: a folder that leads to something kept is looked into instead.</summary>
    private static void Collect(string root, string directory, List<string> doomed)
    {
        foreach (FileSystemInfo entry in SafeInfos(directory))
        {
            if (directory == root
                && (entry.Name.Equals(WorkspaceReset.MarkerFileName, StringComparison.OrdinalIgnoreCase)
                    || entry.Name.Equals(WorkspaceReset.TrashFolderName, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            bool isLink = entry.Attributes.HasFlag(FileAttributes.ReparsePoint);
            bool isDirectory = entry is DirectoryInfo;
            ResetDecision decision = isLink ? ResetDecision.Remove : WorkspaceReset.Decide(Path.GetRelativePath(root, entry.FullName));
            if (decision == ResetDecision.Keep)
            {
                continue;
            }

            if (decision == ResetDecision.Descend && isDirectory)
            {
                Collect(root, entry.FullName, doomed);
                if (!SafeInfos(entry.FullName).Any())
                {
                    doomed.Add(entry.FullName); // an empty folder
                }

                continue;
            }

            doomed.Add(entry.FullName);
        }
    }

    private static bool TryMoveToTrash(string path, string trash)
    {
        try
        {
            Directory.CreateDirectory(trash);
            string target = Path.Combine(trash, Guid.NewGuid().ToString("N"));
            if (Directory.Exists(path))
            {
                Directory.Move(path, target); // a link is moved as itself
            }
            else
            {
                File.Move(path, target);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Files and folders below (and including) <paramref name="path"/>, links counted as one.</summary>
    private static int CountEntries(string path)
    {
        int count = 1;
        Stack<string> pending = new();
        if (Directory.Exists(path) && !IsLink(path))
        {
            pending.Push(path);
        }

        while (pending.Count > 0)
        {
            foreach (FileSystemInfo entry in SafeInfos(pending.Pop()))
            {
                count++;
                if (entry is DirectoryInfo && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    pending.Push(entry.FullName);
                }
            }
        }

        return count;
    }

    /// <summary>Deletes trees one syscall per entry, never following links, and reports progress at most every 100 ms.</summary>
    private sealed class Remover(string root, int total, IProgress<WorkspaceResetProgress>? progress)
    {
        private readonly Stopwatch _sinceReport = Stopwatch.StartNew();
        private readonly List<(string Path, bool IsDirectory)> _failed = [];

        public int Removed { get; private set; }

        public List<string> Failed { get; } = [];

        public void Remove(string path)
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            RemoveEntry(info);
        }

        private void RemoveEntry(FileSystemInfo entry)
        {
            bool isDirectory = entry is DirectoryInfo;
            if (isDirectory && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                foreach (FileSystemInfo child in SafeInfos(entry.FullName))
                {
                    RemoveEntry(child);
                }
            }

            if (TryDelete(entry.FullName, isDirectory, entry.Attributes))
            {
                Removed++;
            }
            else
            {
                _failed.Add((entry.FullName, isDirectory));
            }

            Tick();
        }

        /// <summary>Files held for a moment (antivirus, indexer) usually let go: one more pass after a short pause.</summary>
        public void RetryFailed()
        {
            if (_failed.Count == 0)
            {
                return;
            }

            Thread.Sleep(500);
            foreach ((string path, bool isDirectory) in _failed)
            {
                if (!Directory.Exists(path) && !File.Exists(path))
                {
                    Removed++;
                    continue;
                }

                if (isDirectory && Directory.Exists(path) && !IsLink(path))
                {
                    try
                    {
                        Directory.Delete(path, recursive: true);
                        Removed++;
                        continue;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Reported below.
                    }
                }
                else if (TryDelete(path, isDirectory, FileAttributes.Normal))
                {
                    Removed++;
                    continue;
                }

                Failed.Add(Path.GetRelativePath(root, path));
            }
        }

        private void Tick()
        {
            if (progress is not null && _sinceReport.ElapsedMilliseconds >= 100)
            {
                _sinceReport.Restart();
                progress.Report(new WorkspaceResetProgress(WorkspaceResetPhase.Removing, Math.Min(Removed + _failed.Count, total), total));
            }
        }
    }

    private static IEnumerable<FileSystemInfo> SafeInfos(string directory)
    {
        try
        {
            return new DirectoryInfo(directory).EnumerateFileSystemInfos().ToArray();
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

    private static bool TryDelete(string path, bool isDirectory, FileAttributes attributes)
    {
        try
        {
            if (attributes.HasFlag(FileAttributes.ReadOnly))
            {
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            }

            if (isDirectory)
            {
                Directory.Delete(path, recursive: false); // emptied above; a link goes as itself
            }
            else
            {
                File.Delete(path);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void TryDeleteFile(string path) => TryDelete(path, isDirectory: false, FileAttributes.Normal);

    private static void WaitForExit(int processId, TimeSpan timeout)
    {
        try
        {
            using Process previous = Process.GetProcessById(processId);
            using Process self = Process.GetCurrentProcess();
            if (string.Equals(previous.ProcessName, self.ProcessName, StringComparison.OrdinalIgnoreCase))
            {
                previous.WaitForExit(timeout); // a reused id of another program is not waited for
            }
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
