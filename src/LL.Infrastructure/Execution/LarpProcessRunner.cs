using System.Diagnostics;
using System.Globalization;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Diagnostics;
using LL.Core.Runtimes;
using LL.Core.Updates;
using LL.Infrastructure.System;

namespace LL.Infrastructure.Execution;

public sealed record LarpRunnerOptions(string? CompatibilityWrapperPath = null);

/// <summary>
/// Launches <c>larp.exe</c> the way the upstream <c>bin/launch.ps1</c> (series-x.cmd / series-s.cmd) does:
/// inherited <c>LARP_*</c> cleared, <c>options.ini</c> translated into <c>LARP_*</c> (larp.exe never reads it),
/// DLSS/FSR folders from <c>bin/</c>, the package root as working directory, and output written to <c>logs/play.log</c>.
/// Runs natively on Windows or via a configured compatibility wrapper (Wine/Proton/CrossOver) on macOS/Linux.
/// </summary>
public sealed partial class LarpProcessRunner : ILarpProcessRunner
{
    private readonly IProcessExecutor _processExecutor;
    private readonly WorkspacePaths _paths;
    private readonly ILarpRuntimeManager? _runtimeManager;
    private readonly IRuntimeCatalogService? _runtimeCatalog;
    private readonly LarpRunnerOptions _options;

    public LarpProcessRunner(
        IProcessExecutor processExecutor,
        WorkspacePaths paths,
        LarpRunnerOptions? options = null,
        ILarpRuntimeManager? runtimeManager = null,
        IRuntimeCatalogService? runtimeCatalog = null)
    {
        ArgumentNullException.ThrowIfNull(processExecutor);
        ArgumentNullException.ThrowIfNull(paths);

        _processExecutor = processExecutor;
        _paths = paths;
        _options = options ?? new LarpRunnerOptions();
        _runtimeManager = runtimeManager;
        _runtimeCatalog = runtimeCatalog;
    }

    public async Task<Result<LarpRunOutcome>> RunAsync(
        string runtimeTag,
        LarpInvocationPlan invocationPlan,
        IProgress<string>? outputLog = null,
        IProgress<int>? processStarted = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invocationPlan);

        if (string.IsNullOrWhiteSpace(runtimeTag))
        {
            return Result<LarpRunOutcome>.Failure("runner.invalid_tag", "Runtime tag cannot be empty.");
        }

        LaunchLayout? layout = await ResolveLayoutAsync(runtimeTag, cancellationToken).ConfigureAwait(false);
        if (layout is null)
        {
            return Result<LarpRunOutcome>.Failure(
                "runner.executable_not_found",
                $"Could not locate larp.exe inside runtime '{runtimeTag}'.");
        }

        // Fail fast with a readable reason instead of larp's "Access denied (os error 5)" / exit code 1.
        string? titleExecutable = LarpConfigMapper.FindTitleExecutable(invocationPlan.Arguments);
        if (OperatingSystem.IsWindows() && (string.IsNullOrWhiteSpace(titleExecutable) || !File.Exists(titleExecutable)))
        {
            return Result<LarpRunOutcome>.Failure(
                "runner.title_not_found",
                $"Title executable '{titleExecutable}' was not found. Select the game folder that contains {LarpConfigMapper.TitleExecutableName}.");
        }

        if (SeedSeparateDataDirectory(_paths.DataDirectory, _paths.RuntimeDataRootDirectory, layout.DataDirectory, layout.RuntimeId) is { } seeded)
        {
            outputLog?.Report($"[LL] {seeded}");
        }

        IniDocument? optionsIni = await TryLoadIniAsync(layout.OptionsIniPath, cancellationToken).ConfigureAwait(false);
        string binDirectory = Path.GetDirectoryName(layout.LarpExe) ?? layout.RootPath;
        bool xessAvailable =
            File.Exists(Path.Combine(binDirectory, "xess", "libxess_fg.dll")) &&
            File.Exists(Path.Combine(binDirectory, "xess", "libxell.dll"));
        LarpOptionsEnvironment optionsEnv = LarpOptionsEnvironmentMapper.Build(optionsIni, binDirectory, xessAvailable);

        Directory.CreateDirectory(layout.DataDirectory);
        Directory.CreateDirectory(layout.CacheDirectory);
        if (optionsEnv.EmptyShaderReplaceDirectory is { } emptyShaderReplace)
        {
            Directory.CreateDirectory(emptyShaderReplace);
        }

        // LL profile switches first, then the options.ini translation (same precedence as upstream), then the
        // user's own user.env (runtimes that declare it), then the folders LL manages.
        Dictionary<string, string> env = new(invocationPlan.EnvironmentVariables, StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> kvp in optionsEnv.Variables)
        {
            env[kvp.Key] = kvp.Value;
        }

        if (await ReadsUserEnvFileAsync(layout.RuntimeId, cancellationToken).ConfigureAwait(false))
        {
            UserEnvOverrides userEnv = await TryLoadUserEnvAsync(Path.Combine(layout.RootPath, UserEnvFile.FileName), cancellationToken).ConfigureAwait(false);
            foreach (KeyValuePair<string, string> kvp in userEnv.Variables)
            {
                env[kvp.Key] = kvp.Value;
            }

            if (userEnv.IgnoredLines.Count > 0)
            {
                outputLog?.Report($"[LL] {UserEnvFile.FileName}: ignored line(s) {string.Join(", ", userEnv.IgnoredLines)} (only LARP_* variables are applied; LARP_DATA_DIR and LARP_CACHE_DIR are set by LL).");
            }
        }

        env["LARP_DATA_DIR"] = layout.DataDirectory;
        env["LARP_CACHE_DIR"] = layout.CacheDirectory;

        string targetExecutable;
        List<string> finalArgs;

        if (OperatingSystem.IsWindows())
        {
            targetExecutable = layout.LarpExe;
            finalArgs = [.. invocationPlan.Arguments];
        }
        else
        {
            if (string.IsNullOrWhiteSpace(_options.CompatibilityWrapperPath))
            {
                return Result<LarpRunOutcome>.Failure(
                    "runner.wrapper_required",
                    "Running larp.exe on macOS/Linux requires a configured Wine/Proton/CrossOver compatibility wrapper path.");
            }

            targetExecutable = _options.CompatibilityWrapperPath.Trim();
            finalArgs = [layout.LarpExe, .. invocationPlan.Arguments];
        }

        string logPath = Path.Combine(layout.LogsDirectory, "play.log");
        ProcessStartSpec spec = new(
            targetExecutable,
            finalArgs,
            layout.RootPath,
            env,
            OutputLogPath: logPath,
            ClearInheritedEnvironmentPrefix: "LARP_",
            ProcessStarted: processStarted);

        Result<ProcessExecutionResult> execResult = await _processExecutor
            .RunAsync(spec, outputLog, cancellationToken)
            .ConfigureAwait(false);

        if (execResult.IsFailure)
        {
            return Result<LarpRunOutcome>.Failure(execResult.Error!);
        }

        string? lastError = execResult.Value.ExitCode == 0
            ? null
            : FindLastErrorLine(execResult.Value.StandardOutput, execResult.Value.StandardError);

        return Result<LarpRunOutcome>.Success(new LarpRunOutcome(execResult.Value.ExitCode, logPath, lastError));
    }

    public async Task<Result> RequestCloseAsync(int processId, CancellationToken cancellationToken = default)
    {
        Process process;
        try
        {
            process = Process.GetProcessById(processId);
        }
        catch (ArgumentException)
        {
            return Result.Success(); // Already gone.
        }

        using (process)
        {
            if (process.HasExited)
            {
                return Result.Success();
            }

            if (OperatingSystem.IsWindows())
            {
                // WM_CLOSE to the game window: same as clicking X, so larp/the title exit normally.
                return process.CloseMainWindow()
                    ? Result.Success()
                    : Result.Failure("runner.close_unsupported", "The larp process has no window that can be closed.");
            }

            // macOS/Linux (Wine/Proton): SIGTERM lets the wrapper shut the title down cleanly.
            Result<ProcessExecutionResult> term = await _processExecutor
                .RunAsync(
                    new ProcessStartSpec("kill", ["-TERM", processId.ToString(CultureInfo.InvariantCulture)], Timeout: TimeSpan.FromSeconds(5)),
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return term.IsSuccess && term.Value.ExitCode == 0
                ? Result.Success()
                : Result.Failure("runner.close_unsupported", "SIGTERM could not be delivered to the larp process.");
        }
    }

    /// <summary>Picks the most useful failure line from larp's output tail (ANSI colours stripped).</summary>
    internal static string? FindLastErrorLine(string? standardOutput, string? standardError)
    {
        string[] lines = $"{standardOutput}\n{standardError}"
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(static l => ConsoleText.StripAnsi(l).Trim())
            .Where(static l => l.Length > 0)
            .ToArray();

        return lines.LastOrDefault(static l =>
                   l.StartsWith("Error", StringComparison.OrdinalIgnoreCase) ||
                   l.Contains(" ERROR ", StringComparison.Ordinal) ||
                   l.Contains("panicked", StringComparison.OrdinalIgnoreCase))
               ?? lines.LastOrDefault();
    }

    private async Task<bool> ReadsUserEnvFileAsync(string runtimeId, CancellationToken cancellationToken)
    {
        if (_runtimeCatalog is null)
        {
            return false;
        }

        RuntimeCatalog catalog = (await _runtimeCatalog.GetCatalogAsync(cancellationToken).ConfigureAwait(false)).Catalog;
        return catalog.Find(runtimeId)?.Capabilities.SupportsUserEnvFile == true;
    }

    private static async Task<UserEnvOverrides> TryLoadUserEnvAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            FileInfo file = new(path);
            if (!file.Exists || file.Length > UserEnvFile.MaxBytes)
            {
                return UserEnvOverrides.Empty;
            }

            return UserEnvFile.Parse(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
        }
        catch (IOException)
        {
            return UserEnvOverrides.Empty;
        }
        catch (UnauthorizedAccessException)
        {
            return UserEnvOverrides.Empty;
        }
    }

    internal static string? ResolveLarpExecutable(string runtimeDir)
    {
        if (!Directory.Exists(runtimeDir))
        {
            return null;
        }

        string binCandidate = Path.Combine(runtimeDir, "bin", "larp.exe");
        if (File.Exists(binCandidate))
        {
            return binCandidate;
        }

        string rootCandidate = Path.Combine(runtimeDir, "larp.exe");
        if (File.Exists(rootCandidate))
        {
            return rootCandidate;
        }

        return Directory.EnumerateFiles(runtimeDir, "larp.exe", SearchOption.AllDirectories).FirstOrDefault();
    }

    private async Task<LaunchLayout?> ResolveLayoutAsync(string runtimeTag, CancellationToken cancellationToken)
    {
        LocalLarpInstallation? matched = null;
        if (_runtimeManager is not null)
        {
            Result<IReadOnlyList<LocalLarpInstallation>> installations = await _runtimeManager
                .GetInstallationsAsync(cancellationToken)
                .ConfigureAwait(false);

            matched = installations.IsSuccess
                ? installations.Value.FirstOrDefault(i => string.Equals(i.Id, runtimeTag, StringComparison.OrdinalIgnoreCase))
                : null;
        }

        if (matched is not null && !matched.IsManaged)
        {
            // External package: everything stays inside it, exactly like series-x.cmd (data\, cache\, logs\, options.ini).
            string? exe = File.Exists(matched.ExecutablePath) ? matched.ExecutablePath : ResolveLarpExecutable(matched.RootPath);
            if (exe is null)
            {
                return null;
            }

            string root = matched.RootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return new LaunchLayout(
                exe,
                root,
                matched.DataDirectoryPath,
                Path.Combine(root, "cache"),
                Path.Combine(root, "logs"),
                matched.OptionsIniPath,
                matched.RuntimeId);
        }

        // Managed runtime: program under runtimes/, saves in the shared workspace data/ (survives updates and runtime
        // switches), shader cache per runtime in cache/<runtime>/ so runtimes never invalidate each other's cache.
        string runtimeDir = matched?.RootPath ?? _paths.GetRuntimeDirectory(runtimeTag);
        string? managedExe = matched is not null && File.Exists(matched.ExecutablePath)
            ? matched.ExecutablePath
            : ResolveLarpExecutable(runtimeDir);
        if (managedExe is null)
        {
            return null;
        }

        string managedBin = Path.GetDirectoryName(managedExe) ?? runtimeDir;
        string managedRoot = string.Equals(Path.GetFileName(managedBin), "bin", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(managedBin) ?? runtimeDir
            : managedBin;

        // A runtime that keeps its saves apart (LarpCity Neo) gets data-runtimes/<runtime>/ from the manager.
        string dataDirectory = string.IsNullOrWhiteSpace(matched?.DataDirectoryPath) ? _paths.DataDirectory : matched.DataDirectoryPath;
        return new LaunchLayout(
            managedExe,
            managedRoot,
            dataDirectory,
            _paths.GetRuntimeCacheDirectory(matched?.RuntimeId ?? RuntimeIds.LarpAmd),
            _paths.LogsDirectory,
            matched?.OptionsIniPath ?? Path.Combine(dataDirectory, "options.ini"),
            matched?.RuntimeId ?? RuntimeIds.LarpAmd);
    }

    /// <summary>
    /// First launch of a runtime with its own saves folder: copies the shared <c>data/</c> into it (never the legacy
    /// <c>data/cache</c>), the way LarpCity Neo's <c>copy-from-larp.cmd</c> copies a Larp folder's saves and settings.
    /// The shared folder is only read. Returns a line for the output log, or null when nothing was copied.
    /// </summary>
    public static string? SeedSeparateDataDirectory(string sharedDataDirectory, string runtimeDataRoot, string targetDataDirectory, string runtimeId)
    {
        string shared = Path.GetFullPath(sharedDataDirectory);
        string target = Path.GetFullPath(targetDataDirectory);
        string root = Path.GetFullPath(runtimeDataRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (string.Equals(shared.TrimEnd(Path.DirectorySeparatorChar), target.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
            || !target.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            || Directory.Exists(target)
            || !Directory.Exists(shared))
        {
            return null;
        }

        string staging = target + ".seeding";
        if (Directory.Exists(staging))
        {
            Directory.Delete(staging, recursive: true);
        }

        int copied = 0;
        foreach (string file in Directory.EnumerateFiles(shared, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(shared, file);
            if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0].Equals("cache", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string destination = Path.Combine(staging, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
            copied++;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (Directory.Exists(staging))
        {
            Directory.Move(staging, target);
        }

        return $"Separate saves folder for {runtimeId}: copied {copied} file(s) from '{shared}' to '{target}'. The shared folder was not changed.";
    }

    private static async Task<IniDocument?> TryLoadIniAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        string content = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        Result<IniDocument> parsed = IniParser.Parse(content);
        return parsed.IsSuccess ? parsed.Value : null;
    }

    private sealed record LaunchLayout(
        string LarpExe,
        string RootPath,
        string DataDirectory,
        string CacheDirectory,
        string LogsDirectory,
        string OptionsIniPath,
        string RuntimeId);
}
