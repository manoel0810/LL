using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Runtimes;
using LL.Core.Updates;
using LL.Infrastructure.System;

namespace LL.Infrastructure.Updates;

/// <summary>
/// Manages versioned installations (legacy <c>runtimes/larp/&lt;tag&gt;/</c> and multi-runtime
/// <c>runtimes/&lt;runtime&gt;/[&lt;channel&gt;/]&lt;tag&gt;/</c>) and user-selected external local installations, while keeping
/// <c>data/</c> isolated for non-destructive updates and 1-click rollback. Imported folders are matched to a catalog
/// runtime (<see cref="RuntimeCatalog.Detect"/>).
/// </summary>
public sealed class LarpRuntimeManager : ILarpRuntimeManager
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private const int MaxBuildTextChars = 16 * 1024;
    private readonly WorkspacePaths _paths;
    private readonly bool _useRecycleBin;
    private readonly IRuntimeCatalogService? _catalog;

    /// <param name="paths">Workspace layout.</param>
    /// <param name="useRecycleBin">On Windows, send deleted folders to the Recycle Bin (default) instead of deleting them outright.</param>
    /// <param name="catalog">Runtime catalog used to recognise imported folders; without it every folder is <c>larp-amd</c>.</param>
    public LarpRuntimeManager(WorkspacePaths paths, bool useRecycleBin = true, IRuntimeCatalogService? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
        _useRecycleBin = useRecycleBin;
        _catalog = catalog;
    }

    public Task<Result<IReadOnlyList<string>>> GetInstalledTagsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Directory.Exists(_paths.RuntimesDirectory))
        {
            return Task.FromResult(Result<IReadOnlyList<string>>.Success([]));
        }

        string[] tags = Directory.GetDirectories(_paths.RuntimesDirectory)
            .Select(static dir => Path.GetFileName(dir)!)
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .OrderByDescending(static name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return Task.FromResult(Result<IReadOnlyList<string>>.Success(tags));
    }

    public async Task<Result<string?>> GetActiveTagAsync(CancellationToken cancellationToken = default)
    {
        await RefreshExecutablePathsAsync(cancellationToken).ConfigureAwait(false);
        if (!File.Exists(_paths.ActiveRuntimeFilePath))
        {
            return Result<string?>.Success(null);
        }

        try
        {
            string json = await File.ReadAllTextAsync(_paths.ActiveRuntimeFilePath, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(json);

            if (doc.RootElement.TryGetProperty("activeTag", out JsonElement tagEl) &&
                tagEl.ValueKind == JsonValueKind.String)
            {
                string? tag = tagEl.GetString();
                if (string.IsNullOrWhiteSpace(tag))
                {
                    return Result<string?>.Success(null);
                }

                if (IsManagedInstallationPresent(tag))
                {
                    return Result<string?>.Success(tag);
                }

                List<ExternalInstallationRecord> external = await LoadExternalRecordsAsync(cancellationToken).ConfigureAwait(false);
                if (external.Any(e => string.Equals(e.Id, tag, StringComparison.OrdinalIgnoreCase) && ResolveExternalPackageExecutable(e.RootPath) is not null))
                {
                    return Result<string?>.Success(tag);
                }
            }

            return Result<string?>.Success(null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result<string?>.Failure("runtime.state_read_failed", ex.Message);
        }
    }

    public async Task<Result> ActivateTagAsync(string tagName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tagName))
        {
            return Result.Failure("runtime.invalid_tag", "Runtime tag name cannot be empty.");
        }

        await RefreshExecutablePathsAsync(cancellationToken).ConfigureAwait(false);
        bool isManaged = IsManagedInstallationPresent(tagName);
        bool isExternal = false;

        if (!isManaged)
        {
            List<ExternalInstallationRecord> external = await LoadExternalRecordsAsync(cancellationToken).ConfigureAwait(false);
            isExternal = external.Any(e => string.Equals(e.Id, tagName, StringComparison.OrdinalIgnoreCase) && ResolveExternalPackageExecutable(e.RootPath) is not null);
        }

        if (!isManaged && !isExternal)
        {
            return Result.Failure("runtime.not_installed", $"Runtime '{tagName}' is not installed.");
        }

        try
        {
            Directory.CreateDirectory(_paths.WorkspaceDirectory);
            Directory.CreateDirectory(_paths.DataDirectory);

            string payload = JsonSerializer.Serialize(new { activeTag = tagName, updatedAtUtc = DateTimeOffset.UtcNow });
            string tempPath = $"{_paths.ActiveRuntimeFilePath}.{Guid.NewGuid():N}.tmp";

            await File.WriteAllTextAsync(tempPath, payload, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, _paths.ActiveRuntimeFilePath, overwrite: true);

            return Result.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result.Failure("runtime.activate_failed", ex.Message);
        }
    }

    public async Task<Result<IReadOnlyList<LocalLarpInstallation>>> GetInstallationsAsync(CancellationToken cancellationToken = default)
    {
        await RefreshExecutablePathsAsync(cancellationToken).ConfigureAwait(false);
        List<LocalLarpInstallation> list = [];

        Result<IReadOnlyList<string>> managedResult = await GetInstalledTagsAsync(cancellationToken).ConfigureAwait(false);
        if (managedResult.IsSuccess)
        {
            foreach (string tag in managedResult.Value)
            {
                string root = _paths.GetRuntimeDirectory(tag);
                string exe = ResolveExecutableInRoot(root) ?? Path.Combine(root, "bin", "larp.exe");
                string buildInfo = TryReadFirstLine(Path.Combine(root, "BUILD.txt")) ?? tag;

                list.Add(new LocalLarpInstallation(
                    tag,
                    tag,
                    root,
                    exe,
                    _paths.DataDirectory,
                    Path.Combine(_paths.GetInstallationConfigDirectory(root, isManaged: true), "options.ini"),
                    IsManaged: true,
                    DetectedBuildInfo: buildInfo));
            }
        }

        list.AddRange(EnumerateManagedRuntimeInstallations());

        List<ExternalInstallationRecord> externals = await LoadExternalRecordsAsync(cancellationToken).ConfigureAwait(false);
        foreach (ExternalInstallationRecord ext in externals)
        {
            string? exe = ResolveExternalPackageExecutable(ext.RootPath);
            if (exe is null)
            {
                continue;
            }

            // Folders registered before runtimes were detected carry no runtime: recognise them now (not persisted).
            (string runtimeId, string? channelId) = ext.RuntimeId is { Length: > 0 } known
                ? (known, ext.ChannelId)
                : await DetectRuntimeAsync(ext.RootPath, cancellationToken).ConfigureAwait(false);
            list.Add(BuildExternalModel(ext.Id, ext.RootPath, exe, runtimeId, channelId, _paths.DataDirectory));
        }

        return Result<IReadOnlyList<LocalLarpInstallation>>.Success(list);
    }

    public async Task<Result<LocalLarpInstallation?>> GetActiveInstallationAsync(CancellationToken cancellationToken = default)
    {
        Result<string?> activeRes = await GetActiveTagAsync(cancellationToken).ConfigureAwait(false);
        if (activeRes.IsFailure || string.IsNullOrWhiteSpace(activeRes.Value))
        {
            return Result<LocalLarpInstallation?>.Success(null);
        }

        Result<IReadOnlyList<LocalLarpInstallation>> allRes = await GetInstallationsAsync(cancellationToken).ConfigureAwait(false);
        if (allRes.IsFailure)
        {
            return Result<LocalLarpInstallation?>.Failure(allRes.Error!);
        }

        LocalLarpInstallation? match = allRes.Value.FirstOrDefault(
            i => string.Equals(i.Id, activeRes.Value, StringComparison.OrdinalIgnoreCase));

        return Result<LocalLarpInstallation?>.Success(match);
    }

    public async Task<Result<AdoptedLocalSaves?>> AdoptLocalSavesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (HasSaveFiles(_paths.DataDirectory))
            {
                return Result<AdoptedLocalSaves?>.Success(null);
            }

            List<ExternalInstallationRecord> externals = await LoadExternalRecordsAsync(cancellationToken).ConfigureAwait(false);
            (string Source, DateTime Newest)? best = null;
            foreach (ExternalInstallationRecord ext in externals)
            {
                string source = Path.Combine(ext.RootPath, "data");
                if (!Directory.Exists(source) || Path.GetFullPath(source).Equals(Path.GetFullPath(_paths.DataDirectory), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                DateTime? newest = SaveFiles(source).Select(static f => (DateTime?)File.GetLastWriteTimeUtc(f)).Max();
                if (newest is { } when && (best is null || when > best.Value.Newest))
                {
                    best = (source, when);
                }
            }

            if (best is not { Source: var chosen })
            {
                return Result<AdoptedLocalSaves?>.Success(null);
            }

            // Copy everything to a staging folder first, then move it in: a failed copy never leaves half a save behind.
            string staging = Path.Combine(_paths.WorkspaceDirectory, "data.adopting");
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }

            List<string> copied = [];
            foreach (string file in Directory.EnumerateFiles(chosen, "*", FileTreeEnumeration))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string relative = Path.GetRelativePath(chosen, file);
                if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0].Equals("cache", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string staged = Path.Combine(staging, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
                File.Copy(file, staged);
                copied.Add(relative);
            }

            foreach (string relative in copied)
            {
                string target = Path.Combine(_paths.DataDirectory, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(Path.Combine(staging, relative), target, overwrite: true);
            }

            Directory.Delete(staging, recursive: true);
            string folderName = GetFolderName(Path.GetDirectoryName(chosen) ?? chosen);
            return Result<AdoptedLocalSaves?>.Success(new AdoptedLocalSaves(chosen, folderName, copied.Count));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result<AdoptedLocalSaves?>.Failure("saves.adopt_failed", ex.Message);
        }
    }

    public Task<Result<InstallationDiskUsage>> GetInstallationDiskUsageAsync(LocalLarpInstallation installation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(installation);
        return Task.Run(
            () =>
            {
                try
                {
                    long folder = DirectorySize(installation.RootPath, cancellationToken);
                    if (!installation.IsManaged)
                    {
                        // Same cache folder the runner gives a local folder: its own cache\, part of the folder's size.
                        long ownCache = DirectorySize(Path.Combine(installation.RootPath, "cache"), cancellationToken);
                        return Result<InstallationDiskUsage>.Success(new InstallationDiskUsage(Math.Max(0, folder - ownCache), ownCache, IsShaderCacheShared: false));
                    }

                    long sharedCache = DirectorySize(_paths.GetRuntimeCacheDirectory(installation.RuntimeId), cancellationToken);
                    return Result<InstallationDiskUsage>.Success(new InstallationDiskUsage(folder, sharedCache, IsShaderCacheShared: true));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return Result<InstallationDiskUsage>.Failure("runtime.size_failed", ex.Message);
                }
            },
            cancellationToken);
    }

    private static long DirectorySize(string path, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(path))
        {
            return 0;
        }

        long total = 0;
        foreach (FileInfo file in new DirectoryInfo(path).EnumerateFiles("*", SizeEnumeration))
        {
            cancellationToken.ThrowIfCancellationRequested();
            total += file.Length;
        }

        return total;
    }

    private static readonly EnumerationOptions FileTreeEnumeration = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    private static readonly EnumerationOptions SizeEnumeration = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = true
    };

    /// <summary>Game saves: files under a <c>saves</c> folder (larp keeps them in <c>data/&lt;title&gt;/saves/</c>).</summary>
    private static IEnumerable<string> SaveFiles(string dataDirectory) =>
        Directory.Exists(dataDirectory)
            ? Directory.EnumerateFiles(dataDirectory, "*", FileTreeEnumeration)
                .Where(f => Path.GetRelativePath(dataDirectory, f)
                    .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .Contains("saves", StringComparer.OrdinalIgnoreCase))
            : [];

    private static bool HasSaveFiles(string dataDirectory) => SaveFiles(dataDirectory).Any();

    public async Task<Result<LocalLarpInstallation>> RegisterExternalInstallationAsync(
        string rootDirectoryPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rootDirectoryPath))
        {
            return Result<LocalLarpInstallation>.Failure("runtime.invalid_path", "Installation path cannot be empty.");
        }

        await RefreshExecutablePathsAsync(cancellationToken).ConfigureAwait(false);
        string fullRoot = NormalizeRoot(Path.GetFullPath(rootDirectoryPath.Trim().Trim('"')));
        if (!Directory.Exists(fullRoot))
        {
            return Result<LocalLarpInstallation>.Failure("runtime.dir_not_found", $"Directory '{fullRoot}' does not exist.");
        }

        // Picking the package's bin\ folder is a common slip: use the package root it belongs to.
        if (string.Equals(Path.GetFileName(fullRoot), "bin", StringComparison.OrdinalIgnoreCase) &&
            Path.GetDirectoryName(fullRoot) is { } parent &&
            ResolveExternalPackageExecutable(parent) is not null)
        {
            fullRoot = NormalizeRoot(parent);
        }

        RuntimeDetection? detection = await DetectAsync(fullRoot, cancellationToken).ConfigureAwait(false);
        Result packageCheck = ValidateExternalPackage(fullRoot, detection?.Runtime.PackageLayout);
        if (packageCheck.IsFailure)
        {
            return Result<LocalLarpInstallation>.Failure(packageCheck.Error!);
        }

        string runtimeId = detection?.Runtime.Id ?? RuntimeIds.LarpAmd;
        string? channelId = detection?.ChannelId;
        string exe = FindExecutable(fullRoot, detection?.Runtime.PackageLayout.ExecutableRelativePaths ?? DefaultExecutableRelativePaths)!;
        List<ExternalInstallationRecord> records = await LoadExternalRecordsAsync(cancellationToken).ConfigureAwait(false);
        int existingIndex = records.FindIndex(r =>
            string.Equals(NormalizeRoot(r.RootPath), fullRoot, StringComparison.OrdinalIgnoreCase));

        string id = existingIndex >= 0 ? records[existingIndex].Id : ComputeExternalId(fullRoot);
        ExternalInstallationRecord record = new(id, fullRoot, runtimeId, channelId);
        if (existingIndex < 0 || records[existingIndex] != record)
        {
            if (existingIndex >= 0)
            {
                records[existingIndex] = record;
            }
            else
            {
                records.Add(record);
            }

            await SaveExternalRecordsAsync(records, cancellationToken).ConfigureAwait(false);
        }

        LocalLarpInstallation model = BuildExternalModel(id, fullRoot, exe, runtimeId, channelId, _paths.DataDirectory);
        Result activateRes = await ActivateTagAsync(id, cancellationToken).ConfigureAwait(false);
        if (activateRes.IsFailure)
        {
            return Result<LocalLarpInstallation>.Failure(activateRes.Error!);
        }

        return Result<LocalLarpInstallation>.Success(model);
    }

    /// <summary>
    /// A usable larp package has the program in <c>bin\larp.exe</c> next to its own <c>bin\shader-replace</c>
    /// (upstream: "use the whole package") and package metadata (<c>BUILD.txt</c> or <c>options.ini</c>). With a detected
    /// runtime, its <see cref="RuntimePackageLayout"/> decides the required folders and metadata files instead.
    /// </summary>
    internal static Result ValidateExternalPackage(string root, RuntimePackageLayout? layout = null)
    {
        IReadOnlyList<string> executables = layout?.ExecutableRelativePaths is { Count: > 0 } own ? own : DefaultExecutableRelativePaths;
        if (FindExecutable(root, executables) is null)
        {
            return Result.Failure(
                "runtime.package_missing_exe",
                $"'{root}' is not a larp package: {string.Join(" / ", executables.Select(ToNativePath))} was not found.");
        }

        IReadOnlyList<string> requiredDirectories = layout?.RequiredDirectories ?? ["bin/shader-replace"];
        // A layout with no metadata files needs none (MiniXS is one program); no layout keeps larp's own.
        IReadOnlyList<string> metadataFiles = layout?.MetadataFilesAny ?? ["BUILD.txt", "options.ini"];

        List<string> missing = [];
        foreach (string directory in requiredDirectories)
        {
            if (!Directory.Exists(Path.Combine(root, ToNativePath(directory))))
            {
                missing.Add(ToNativePath(directory));
            }
        }

        if (metadataFiles.Count > 0 && !metadataFiles.Any(f => File.Exists(Path.Combine(root, ToNativePath(f)))))
        {
            missing.Add(string.Join(" / ", metadataFiles));
        }

        return missing.Count == 0
            ? Result.Success()
            : Result.Failure("runtime.package_incomplete", $"'{root}' is an incomplete larp package; missing: {string.Join(", ", missing)}.");
    }

    public async Task<Result> RemoveExternalInstallationAsync(string installationId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(installationId))
        {
            return Result.Failure("runtime.invalid_tag", "Installation ID cannot be empty.");
        }

        List<ExternalInstallationRecord> records = await LoadExternalRecordsAsync(cancellationToken).ConfigureAwait(false);
        int removed = records.RemoveAll(r => string.Equals(r.Id, installationId, StringComparison.OrdinalIgnoreCase));
        if (removed == 0)
        {
            return Result.Failure("runtime.not_installed", $"External installation '{installationId}' was not found.");
        }

        await SaveExternalRecordsAsync(records, cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    public async Task<Result<IReadOnlyList<MissingLarpInstallation>>> PruneMissingInstallationsAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            await RefreshExecutablePathsAsync(cancellationToken).ConfigureAwait(false);
            List<MissingLarpInstallation> missing = [];
            List<ExternalInstallationRecord> records = await LoadExternalRecordsAsync(cancellationToken).ConfigureAwait(false);
            List<ExternalInstallationRecord> kept = [];

            foreach (ExternalInstallationRecord record in records)
            {
                if (ResolveExternalPackageExecutable(record.RootPath) is null)
                {
                    MissingInstallationReason reason = Directory.Exists(record.RootPath)
                        ? MissingInstallationReason.InvalidPackage
                        : MissingInstallationReason.NotFound;
                    missing.Add(new MissingLarpInstallation(record.Id, GetFolderName(record.RootPath), record.RootPath, IsManaged: false, reason));
                }
                else
                {
                    kept.Add(record);
                }
            }

            if (kept.Count != records.Count)
            {
                await SaveExternalRecordsAsync(kept, cancellationToken).ConfigureAwait(false);
            }

            // A managed runtime folder deleted by hand leaves a dangling active pointer; clear it (data/ stays untouched).
            string? activeTag = await ReadRawActiveTagAsync(cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(activeTag))
            {
                string managedRoot = _paths.GetManagedInstallationDirectory(activeTag) ?? _paths.RuntimesRootDirectory;
                bool managedPresent = _paths.GetManagedInstallationDirectory(activeTag) is { } activeRoot
                    && ResolveExecutableInRoot(activeRoot) is not null;
                bool externalPresent = kept.Any(r => string.Equals(r.Id, activeTag, StringComparison.OrdinalIgnoreCase));

                if (!managedPresent && !externalPresent)
                {
                    if (!missing.Any(m => string.Equals(m.Id, activeTag, StringComparison.OrdinalIgnoreCase)))
                    {
                        missing.Add(new MissingLarpInstallation(activeTag, activeTag, managedRoot, IsManaged: true));
                    }

                    File.Delete(_paths.ActiveRuntimeFilePath);
                }
            }

            return Result<IReadOnlyList<MissingLarpInstallation>>.Success(missing);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result<IReadOnlyList<MissingLarpInstallation>>.Failure("runtime.prune_failed", ex.Message);
        }
    }

    public async Task<Result> DeleteInstallationAsync(
        string installationId,
        bool deleteData,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(installationId))
        {
            return Result.Failure("runtime.invalid_tag", "Installation ID cannot be empty.");
        }

        try
        {
            string? activeTag = await ReadRawActiveTagAsync(cancellationToken).ConfigureAwait(false);
            List<ExternalInstallationRecord> records = await LoadExternalRecordsAsync(cancellationToken).ConfigureAwait(false);
            ExternalInstallationRecord? external = records.FirstOrDefault(r =>
                string.Equals(r.Id, installationId, StringComparison.OrdinalIgnoreCase));

            if (external is not null)
            {
                // LL does not own a local folder: only unregister it, and delete its data\ only when asked.
                records.Remove(external);
                await SaveExternalRecordsAsync(records, cancellationToken).ConfigureAwait(false);
                if (deleteData)
                {
                    DeleteDirectorySafely(Path.Combine(external.RootPath, "data"));
                }
            }
            else
            {
                string? resolved = _paths.GetManagedInstallationDirectory(installationId);
                string runtimesRoot = Path.GetFullPath(_paths.RuntimesRootDirectory) + Path.DirectorySeparatorChar;
                string runtimeDir = resolved is null ? string.Empty : Path.GetFullPath(resolved);
                if (resolved is null || !runtimeDir.StartsWith(runtimesRoot, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(runtimeDir))
                {
                    return Result.Failure("runtime.not_installed", $"Installation '{installationId}' was not found.");
                }

                DeleteDirectorySafely(runtimeDir);
                RemoveEmptyParents(runtimeDir, runtimesRoot);
                if (deleteData)
                {
                    DeleteDirectorySafely(_paths.DataDirectory);
                }
            }

            if (string.Equals(activeTag, installationId, StringComparison.OrdinalIgnoreCase) && File.Exists(_paths.ActiveRuntimeFilePath))
            {
                File.Delete(_paths.ActiveRuntimeFilePath);
            }

            return Result.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result.Failure("runtime.delete_failed", ex.Message);
        }
    }

    /// <summary>Sends a folder to the Recycle Bin on Windows (recoverable); deletes it elsewhere.</summary>
    private void DeleteDirectorySafely(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        if (_useRecycleBin && OperatingSystem.IsWindows())
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(
                path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            return;
        }

        Directory.Delete(path, recursive: true);
    }

    /// <summary>
    /// Where the runtimes keep their program, relative to the package root: larp's <c>bin/larp.exe</c> and every
    /// <c>executableRelativePaths</c> of the catalog (VODKA's <c>vodka.exe</c> sits at the root). Refreshed from the
    /// catalog by the async entry points; the defaults alone until then.
    /// </summary>
    private IReadOnlyList<string> _executableRelativePaths = DefaultExecutableRelativePaths;

    private static readonly string[] DefaultExecutableRelativePaths = ["bin/larp.exe"];

    private async Task RefreshExecutablePathsAsync(CancellationToken cancellationToken)
    {
        if (_catalog is null)
        {
            return;
        }

        RuntimeCatalog catalog = (await _catalog.GetCatalogAsync(cancellationToken).ConfigureAwait(false)).Catalog;
        _executableRelativePaths = [.. DefaultExecutableRelativePaths
            .Concat(catalog.Runtimes.SelectMany(static r => r.PackageLayout.ExecutableRelativePaths))
            .Select(static p => p.Replace('\\', '/'))
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private string? ResolveExternalPackageExecutable(string root) => FindExecutable(root, _executableRelativePaths);

    private static string? FindExecutable(string root, IEnumerable<string> relativePaths) =>
        relativePaths.Select(p => Path.Combine(root, ToNativePath(p))).FirstOrDefault(File.Exists);

    private static string NormalizeRoot(string path) =>
        Path.TrimEndingDirectorySeparator(path.Trim());

    public string? ResolveExecutablePath(string tagName) =>
        _paths.GetManagedInstallationDirectory(tagName) is { } root ? ResolveExecutableInRoot(root) : null;

    private bool IsManagedInstallationPresent(string installationId) =>
        _paths.GetManagedInstallationDirectory(installationId) is { } root && Directory.Exists(root);

    /// <summary>Installations LL created in the multi-runtime layout: every folder below <c>runtimes/</c> with an <c>ll-runtime.json</c>.</summary>
    private IEnumerable<LocalLarpInstallation> EnumerateManagedRuntimeInstallations()
    {
        if (!Directory.Exists(_paths.RuntimesRootDirectory))
        {
            yield break;
        }

        foreach (string runtimeDir in Directory.GetDirectories(_paths.RuntimesRootDirectory).Order(StringComparer.OrdinalIgnoreCase))
        {
            if (string.Equals(Path.GetFileName(runtimeDir), ManagedInstallationIds.LegacyFolder, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            IEnumerable<string> candidates = Directory.GetDirectories(runtimeDir)
                .SelectMany(static d => new[] { d }.Concat(Directory.GetDirectories(d)));
            foreach (string root in candidates.OrderByDescending(static d => d, StringComparer.OrdinalIgnoreCase))
            {
                if (RuntimeInstallMarkerFile.TryRead(root) is not { } marker)
                {
                    continue;
                }

                string id = Path.GetRelativePath(_paths.RuntimesRootDirectory, root).Replace(Path.DirectorySeparatorChar, '/');
                if (!ManagedInstallationIds.TryGetSegments(id, out _))
                {
                    continue;
                }

                yield return new LocalLarpInstallation(
                    id,
                    marker.Tag,
                    root,
                    ResolveExecutableInRoot(root) ?? Path.Combine(root, "bin", "larp.exe"),
                    _paths.DataDirectory,
                    Path.Combine(_paths.GetInstallationConfigDirectory(root, isManaged: true), "options.ini"),
                    IsManaged: true,
                    DetectedBuildInfo: TryReadFirstLine(Path.Combine(root, "BUILD.txt")) ?? marker.Tag,
                    RuntimeId: marker.RuntimeId,
                    ChannelId: marker.ChannelId,
                    InstallMode: marker.InstallMode);
            }
        }
    }

    /// <summary>Deletes now-empty <c>&lt;channel&gt;</c> / <c>&lt;runtime&gt;</c> folders left after removing an installation.</summary>
    private static void RemoveEmptyParents(string deletedDirectory, string runtimesRoot)
    {
        string? parent = Path.GetDirectoryName(deletedDirectory);
        while (parent is not null
               && (parent + Path.DirectorySeparatorChar).StartsWith(runtimesRoot, StringComparison.OrdinalIgnoreCase)
               && !string.Equals(parent + Path.DirectorySeparatorChar, runtimesRoot, StringComparison.OrdinalIgnoreCase)
               && Directory.Exists(parent)
               && !Directory.EnumerateFileSystemEntries(parent).Any())
        {
            Directory.Delete(parent);
            parent = Path.GetDirectoryName(parent);
        }
    }

    private async Task<(string RuntimeId, string? ChannelId)> DetectRuntimeAsync(string root, CancellationToken cancellationToken)
    {
        RuntimeDetection? detection = await DetectAsync(root, cancellationToken).ConfigureAwait(false);
        return (detection?.Runtime.Id ?? RuntimeIds.LarpAmd, detection?.ChannelId);
    }

    /// <summary>Which catalog runtime a package folder is, from its <c>ll-runtime.json</c>, <c>BUILD.txt</c> and marker files.</summary>
    private async Task<RuntimeDetection?> DetectAsync(string root, CancellationToken cancellationToken)
    {
        if (_catalog is null)
        {
            return null;
        }

        RuntimeCatalog catalog = (await _catalog.GetCatalogAsync(cancellationToken).ConfigureAwait(false)).Catalog;
        List<string> present = [];
        foreach (string marker in catalog.Runtimes.SelectMany(static r => r.DetectionSignatures.MarkerFilesAny).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string candidate = Path.Combine(root, ToNativePath(marker));
            if (File.Exists(candidate) || Directory.Exists(candidate))
            {
                present.Add(marker);
            }
        }

        RuntimeInstallMarker? declared = RuntimeInstallMarkerFile.TryRead(root);
        return catalog.Detect(new LocalPackageSnapshot(
            GetFolderName(root),
            present,
            TryReadText(Path.Combine(root, "BUILD.txt"), MaxBuildTextChars),
            declared?.RuntimeId,
            declared?.ChannelId));
    }

    private static string ToNativePath(string relative) =>
        relative.Replace('\\', '/').TrimEnd('/').Replace('/', Path.DirectorySeparatorChar);

    private static string? TryReadText(string path, int maxChars)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using StreamReader reader = new(path, Utf8NoBom);
            char[] buffer = new char[maxChars];
            int read = reader.ReadBlock(buffer, 0, maxChars);
            return new string(buffer, 0, read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private string? ResolveExecutableInRoot(string runtimeDir)
    {
        if (!Directory.Exists(runtimeDir))
        {
            return null;
        }

        if (FindExecutable(runtimeDir, [.. _executableRelativePaths, "larp.exe"]) is { } direct)
        {
            return direct;
        }

        HashSet<string> names = new(_executableRelativePaths.Select(static p => Path.GetFileName(p)), StringComparer.OrdinalIgnoreCase);
        return Directory.EnumerateFiles(runtimeDir, "*.exe", SearchOption.AllDirectories).FirstOrDefault(f => names.Contains(Path.GetFileName(f)));
    }

    private static string GetFolderName(string rootPath)
    {
        string folderName = Path.GetFileName(rootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrWhiteSpace(folderName) ? rootPath : folderName;
    }

    private async Task<string?> ReadRawActiveTagAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_paths.ActiveRuntimeFilePath))
        {
            return null;
        }

        try
        {
            string json = await File.ReadAllTextAsync(_paths.ActiveRuntimeFilePath, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("activeTag", out JsonElement tagEl) && tagEl.ValueKind == JsonValueKind.String
                ? tagEl.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// A local folder. Its saves go to the shared <paramref name="sharedDataDirectory"/> like every other installation,
    /// so switching runtimes never leaves them behind (the folder's own <c>data/</c> is copied there once, see
    /// <see cref="AdoptLocalSavesAsync"/>). Its <c>options.ini</c> stays where the package keeps it.
    /// </summary>
    private static LocalLarpInstallation BuildExternalModel(string id, string rootPath, string exePath, string runtimeId, string? channelId, string sharedDataDirectory)
    {
        string folderName = GetFolderName(rootPath);

        string dataDir = sharedDataDirectory;
        string optionsIni = File.Exists(Path.Combine(rootPath, "options.ini"))
            ? Path.Combine(rootPath, "options.ini")
            : Path.Combine(rootPath, "data", "options.ini");

        string? buildInfo = TryReadFirstLine(Path.Combine(rootPath, "BUILD.txt"));
        string? gameDir = TryReadFirstLine(Path.Combine(rootPath, "game-dir.txt"));
        string? launcherIni = TryReadFirstLine(Path.Combine(rootPath, "launcher.ini"));

        ConsoleProfile? consoleProfile = launcherIni?.Trim().ToLowerInvariant() switch
        {
            "x" or "series-x" => ConsoleProfile.SeriesX,
            "s" or "series-s" => ConsoleProfile.SeriesS,
            _ => null
        };

        return new LocalLarpInstallation(
            id,
            folderName,
            rootPath,
            exePath,
            dataDir,
            optionsIni,
            IsManaged: false,
            DetectedBuildInfo: buildInfo,
            DetectedGameDirectory: gameDir,
            DetectedConsoleProfile: consoleProfile,
            RuntimeId: runtimeId,
            ChannelId: channelId);
    }

    private static string? TryReadFirstLine(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            string? line = File.ReadLines(path, Utf8NoBom).FirstOrDefault(static l => !string.IsNullOrWhiteSpace(l));
            return line?.Trim();
        }
        catch
        {
            return null;
        }
    }

    private static string ComputeExternalId(string fullRootPath)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(fullRootPath.ToUpperInvariant()));
        return $"local-{Convert.ToHexStringLower(hash)[..8]}";
    }

    private async Task<List<ExternalInstallationRecord>> LoadExternalRecordsAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_paths.ExternalRuntimesFilePath))
        {
            return [];
        }

        try
        {
            string json = await File.ReadAllTextAsync(_paths.ExternalRuntimesFilePath, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<List<ExternalInstallationRecord>>(json) ?? [];
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return [];
        }
    }

    private async Task SaveExternalRecordsAsync(List<ExternalInstallationRecord> records, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_paths.WorkspaceDirectory);
        string json = JsonSerializer.Serialize(records, new JsonSerializerOptions { WriteIndented = true });
        string tempPath = $"{_paths.ExternalRuntimesFilePath}.{Guid.NewGuid():N}.tmp";

        await File.WriteAllTextAsync(tempPath, json, Utf8NoBom, cancellationToken).ConfigureAwait(false);
        File.Move(tempPath, _paths.ExternalRuntimesFilePath, overwrite: true);
    }

    /// <summary>Entry of <c>external-runtimes.json</c>. Runtime and channel are absent in files written before multi-runtime.</summary>
    private sealed record ExternalInstallationRecord(string Id, string RootPath, string? RuntimeId = null, string? ChannelId = null);
}
