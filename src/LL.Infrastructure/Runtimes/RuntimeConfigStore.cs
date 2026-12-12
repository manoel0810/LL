using System.Security.Cryptography;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Runtimes;
using LL.Core.Updates;
using LL.Infrastructure.System;

namespace LL.Infrastructure.Runtimes;

/// <summary>File side of <see cref="IRuntimeConfigStore"/> (rules in <see cref="RuntimeConfigIsolation"/>).</summary>
public sealed class RuntimeConfigStore : IRuntimeConfigStore
{
    private readonly WorkspacePaths _paths;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public RuntimeConfigStore(WorkspacePaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
    }

    private string OwnerPath => Path.Combine(_paths.DataDirectory, RuntimeConfigIsolation.OwnerFileName);

    public string GetConfigDirectory(LocalLarpInstallation installation)
    {
        ArgumentNullException.ThrowIfNull(installation);
        return _paths.GetInstallationConfigDirectory(installation.RootPath, installation.IsManaged);
    }

    public Task<Result> EnsureAsync(LocalLarpInstallation installation, CancellationToken cancellationToken = default) =>
        GuardedAsync(() => EnsureCoreAsync(installation, cancellationToken), cancellationToken);

    public Task<Result> SwapInAsync(LocalLarpInstallation installation, CancellationToken cancellationToken = default) =>
        GuardedAsync(async () =>
        {
            string config = await EnsureCoreAsync(installation, cancellationToken).ConfigureAwait(false);
            await TakeBackAsync(cancellationToken).ConfigureAwait(false);

            Dictionary<string, string?> hashes = new(StringComparer.OrdinalIgnoreCase);
            foreach (string file in RuntimeConfigIsolation.TitleFiles)
            {
                string own = Path.Combine(config, file);
                string shared = Path.Combine(_paths.DataDirectory, file);
                if (File.Exists(own))
                {
                    CopyFile(own, shared);
                }
                else if (File.Exists(shared))
                {
                    // Taken back above (or adopted): this installation starts with the runtime's own defaults.
                    File.Delete(shared);
                }

                hashes[file] = await HashAsync(shared, cancellationToken).ConfigureAwait(false);
            }

            await WriteOwnerAsync(new RuntimeConfigOwner(installation.Id, config, hashes), cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    public Task<Result> SwapOutAsync(CancellationToken cancellationToken = default) =>
        GuardedAsync(() => TakeBackAsync(cancellationToken), cancellationToken);

    private async Task<Result> GuardedAsync(Func<Task> action, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await action().ConfigureAwait(false);
            return Result.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Failure("runtime_config.io_failed", ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<string> EnsureCoreAsync(LocalLarpInstallation installation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(installation);
        string config = GetConfigDirectory(installation);
        Directory.CreateDirectory(config);
        string marker = Path.Combine(config, RuntimeConfigIsolation.InstallationFileName);
        if (!File.Exists(marker))
        {
            await File.WriteAllTextAsync(
                marker,
                RuntimeConfigIsolation.Serialize(new RuntimeConfigInstallation(installation.Id, installation.RuntimeId)),
                cancellationToken).ConfigureAwait(false);
        }

        if (installation.IsManaged)
        {
            foreach (string file in RuntimeConfigIsolation.OptionFiles)
            {
                string own = Path.Combine(config, file);
                // A new version starts from its runtime's latest; the first time, from the once-shared data/ file, else
                // from the package's own options.ini.
                string? source = NewestOfRuntime(installation, config, file)
                    ?? Existing(Path.Combine(_paths.DataDirectory, file))
                    ?? (file == "options.ini" ? Existing(Path.Combine(installation.RootPath, file)) : null);
                if (!File.Exists(own) && source is not null)
                {
                    CopyFile(source, own);
                }
            }
        }

        RuntimeConfigOwner? owner = await ReadOwnerAsync(cancellationToken).ConfigureAwait(false);
        if (owner is null)
        {
            // First time: the shared title files were this installation's (the one in use), kept once as they were.
            Dictionary<string, string?> hashes = new(StringComparer.OrdinalIgnoreCase);
            foreach (string file in RuntimeConfigIsolation.TitleFiles)
            {
                string shared = Path.Combine(_paths.DataDirectory, file);
                if (File.Exists(shared))
                {
                    string kept = Path.Combine(_paths.ConfigBeforeIsolationDirectory, file);
                    if (!File.Exists(kept))
                    {
                        CopyFile(shared, kept);
                    }

                    if (!File.Exists(Path.Combine(config, file)))
                    {
                        CopyFile(shared, Path.Combine(config, file));
                    }
                }

                hashes[file] = await HashAsync(shared, cancellationToken).ConfigureAwait(false);
            }

            await WriteOwnerAsync(new RuntimeConfigOwner(installation.Id, config, hashes), cancellationToken).ConfigureAwait(false);
            return config;
        }

        foreach (string file in RuntimeConfigIsolation.TitleFiles)
        {
            string own = Path.Combine(config, file);
            if (!File.Exists(own) && NewestOfRuntime(installation, config, file) is { } source)
            {
                CopyFile(source, own);
            }
        }

        return config;
    }

    /// <summary>Copies the title files the game changed since they were put in place back to their installation.</summary>
    private async Task TakeBackAsync(CancellationToken cancellationToken)
    {
        if (await ReadOwnerAsync(cancellationToken).ConfigureAwait(false) is not { } owner)
        {
            return;
        }

        Dictionary<string, string?> hashes = new(owner.Hashes, StringComparer.OrdinalIgnoreCase);
        bool changed = false;
        foreach (string file in RuntimeConfigIsolation.TitleFiles)
        {
            string shared = Path.Combine(_paths.DataDirectory, file);
            string? current = await HashAsync(shared, cancellationToken).ConfigureAwait(false);
            if (RuntimeConfigIsolation.NeedsTakingBack(hashes.GetValueOrDefault(file), current) && IsInsideConfigRoot(owner.ConfigDirectory))
            {
                CopyFile(shared, Path.Combine(owner.ConfigDirectory, file));
                hashes[file] = current;
                changed = true;
            }
        }

        if (changed)
        {
            await WriteOwnerAsync(owner with { Hashes = hashes }, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The newest copy of <paramref name="file"/> in another configuration folder of the same runtime.</summary>
    private string? NewestOfRuntime(LocalLarpInstallation installation, string ownConfig, string file)
    {
        if (!Directory.Exists(_paths.ConfigRootDirectory))
        {
            return null;
        }

        string own = Path.GetFullPath(ownConfig);
        return Directory.EnumerateFiles(_paths.ConfigRootDirectory, RuntimeConfigIsolation.InstallationFileName, SearchOption.AllDirectories)
            .Select(static marker => (Folder: Path.GetDirectoryName(marker)!, Record: RuntimeConfigIsolation.DeserializeInstallation(TryRead(marker))))
            .Where(c => c.Record is not null &&
                        string.Equals(c.Record.RuntimeId, installation.RuntimeId, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(Path.GetFullPath(c.Folder), own, StringComparison.OrdinalIgnoreCase))
            .Select(c => Path.Combine(c.Folder, file))
            .Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    private bool IsInsideConfigRoot(string folder)
    {
        string root = Path.GetFullPath(_paths.ConfigRootDirectory) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(folder).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<RuntimeConfigOwner?> ReadOwnerAsync(CancellationToken cancellationToken) =>
        File.Exists(OwnerPath)
            ? RuntimeConfigIsolation.DeserializeOwner(await File.ReadAllTextAsync(OwnerPath, cancellationToken).ConfigureAwait(false))
            : null;

    private async Task WriteOwnerAsync(RuntimeConfigOwner owner, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_paths.DataDirectory);
        string temp = $"{OwnerPath}.{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(temp, RuntimeConfigIsolation.Serialize(owner), cancellationToken).ConfigureAwait(false);
        File.Move(temp, OwnerPath, overwrite: true);
    }

    private static async Task<string?> HashAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
    }

    private static void CopyFile(string source, string destination)
    {
        if (Path.GetDirectoryName(destination) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
        }

        string temp = $"{destination}.{Guid.NewGuid():N}.tmp";
        File.Copy(source, temp, overwrite: true);
        File.Move(temp, destination, overwrite: true);
    }

    private static string? Existing(string path) => File.Exists(path) ? path : null;

    private static string? TryRead(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (IOException)
        {
            return null;
        }
    }
}
