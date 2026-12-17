using System.Diagnostics;
using System.Globalization;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Diagnostics;
using LL.Core.Runtimes;
using LL.Core.Updates;
using LL.Infrastructure.System;
using LL.Infrastructure.Updates;

using LL.Infrastructure.Runtimes;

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
    private readonly IRuntimeConfigStore _configStore;

    public LarpProcessRunner(
        IProcessExecutor processExecutor,
        WorkspacePaths paths,
        LarpRunnerOptions? options = null,
        ILarpRuntimeManager? runtimeManager = null,
        IRuntimeCatalogService? runtimeCatalog = null,
        IRuntimeConfigStore? configStore = null)
    {
        ArgumentNullException.ThrowIfNull(processExecutor);
        ArgumentNullException.ThrowIfNull(paths);

        _processExecutor = processExecutor;
        _paths = paths;
        _options = options ?? new LarpRunnerOptions();
        _runtimeManager = runtimeManager;
        _runtimeCatalog = runtimeCatalog;
        _configStore = configStore ?? new RuntimeConfigStore(paths);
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

        // A runtime whose zip leaves part of itself out (VODKA: Direct3D 12 Agility SDK...) is completed first.
        if (_runtimeCatalog is not null
            && (await _runtimeCatalog.GetCatalogAsync(cancellationToken).ConfigureAwait(false)).Catalog.Find(layout.RuntimeId) is { PackageLayout.Setup: not null } setupRuntime)
        {
            Result setup = await new RuntimePackageSetup(_processExecutor)
                .EnsureAsync(layout.RootPath, setupRuntime.PackageLayout, outputLog, cancellationToken)
                .ConfigureAwait(false);
            if (setup.IsFailure)
            {
                return Result<LarpRunOutcome>.Failure(setup.Error!);
            }
        }

        if (_runtimeManager is not null
            && await _runtimeManager.AdoptLocalSavesAsync(cancellationToken).ConfigureAwait(false) is { IsSuccess: true, Value: { } adopted })
        {
            outputLog?.Report($"[LL] Copied {adopted.FileCount} save file(s) from '{adopted.SourceDataDirectory}' into the shared saves folder '{_paths.DataDirectory}'.");
        }

        // The installation's own configuration exists before options.ini is read (a new version starts from its runtime's latest).
        Result ensured = await _configStore.EnsureAsync(layout.Installation, cancellationToken).ConfigureAwait(false);
        if (ensured.IsFailure)
        {
            return Result<LarpRunOutcome>.Failure(ensured.Error!);
        }

        IniDocument? optionsIni = await TryLoadIniAsync(layout.OptionsIniPath, cancellationToken).ConfigureAwait(false);
        string binDirectory = Path.GetDirectoryName(layout.LarpExe) ?? layout.RootPath;
        bool xessAvailable =
            File.Exists(Path.Combine(binDirectory, "xess", "libxess_fg.dll")) &&
            File.Exists(Path.Combine(binDirectory, "xess", "libxell.dll"));
        // Each family translates options.ini as its own start script does (larp-amd's keys mean nothing to LarpCity).
        RuntimeManifest? launchedManifest = _runtimeCatalog is null
            ? null
            : (await _runtimeCatalog.GetCatalogAsync(cancellationToken).ConfigureAwait(false)).Catalog.Find(layout.RuntimeId);
        LarpOptionsEnvironment optionsEnv = RuntimeOptionsEnvironment.Build(
            launchedManifest?.AdapterFamily ?? RuntimeAdapterFamily.LarpAmd,
            optionsIni,
            binDirectory,
            xessAvailable,
            layout.LogsDirectory);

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

        // Runtimes that declare their launcher's options (launcher-options.json beside larp.exe): the start script's own
        // switches (launcher.ini, after options.ini as upstream) and the keys of controls.ini.
        await ApplyDeclaredOptionsAsync(env, binDirectory, layout.OptionsIniPath, cancellationToken).ConfigureAwait(false);

        if (launchedManifest is not null)
        {
            RuntimeLaunchPlanner.ApplyMfgUnlockerPath(launchedManifest.Capabilities, env, binDirectory, File.Exists);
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

        if (launchedManifest?.PackageLayout.Launch is { } launchScript)
        {
            // Started by the package's own script (VIctory Bogdy: scripts/PLAY_AMD.ps1 in PowerShell 7), which sets
            // the engine's own switches; LL hands it the game, saves, cache and log folders.
            Result<(string Shell, List<string> Arguments)> scripted = PlanScriptLaunch(launchScript, layout, titleExecutable);
            if (scripted.IsFailure)
            {
                return Result<LarpRunOutcome>.Failure(scripted.Error!);
            }

            Directory.CreateDirectory(layout.LogsDirectory);
            targetExecutable = scripted.Value.Shell;
            finalArgs = scripted.Value.Arguments;
            outputLog?.Report($"[LL] {Path.GetFileName(targetExecutable)} {launchScript.ScriptRelativePath} {string.Join(' ', finalArgs.SkipWhile(a => a != "-File").Skip(2))}");
        }
        else if (OperatingSystem.IsWindows())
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

        // The installation's own title files (settings.ini, ...) go in beside the shared saves for this session and
        // come back after it, whatever its outcome.
        Result swappedIn = await _configStore.SwapInAsync(layout.Installation, cancellationToken).ConfigureAwait(false);
        if (swappedIn.IsFailure)
        {
            return Result<LarpRunOutcome>.Failure(swappedIn.Error!);
        }

        Result<ProcessExecutionResult> execResult;
        try
        {
            execResult = await _processExecutor
                .RunAsync(spec, outputLog, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            Result swappedOut = await _configStore.SwapOutAsync(CancellationToken.None).ConfigureAwait(false);
            if (swappedOut.IsFailure)
            {
                outputLog?.Report($"[LL] The session's settings could not be kept for its installation: {swappedOut.Error!.Message}");
            }
        }

        if (execResult.IsFailure)
        {
            return Result<LarpRunOutcome>.Failure(execResult.Error!);
        }

        string? lastError = execResult.Value.ExitCode == 0
            ? null
            : FindLastErrorLine(execResult.Value.StandardOutput, execResult.Value.StandardError);

        return Result<LarpRunOutcome>.Success(new LarpRunOutcome(execResult.Value.ExitCode, logPath, lastError));
    }

    /// <summary>The PowerShell and its arguments that run the package's start script with LL's folders.</summary>
    private static Result<(string Shell, List<string> Arguments)> PlanScriptLaunch(
        RuntimeLaunchScript launch,
        LaunchLayout layout,
        string? titleExecutable)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Result<(string, List<string>)>.Failure(
                "runner.script_launch_unsupported",
                $"This runtime is started by its Windows script '{launch.ScriptRelativePath}', which LL runs only on Windows.");
        }

        string root = Path.GetFullPath(layout.RootPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string script = Path.GetFullPath(Path.Combine(root, launch.ScriptRelativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!script.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(script))
        {
            return Result<(string, List<string>)>.Failure(
                "runner.executable_not_found",
                $"The start script '{launch.ScriptRelativePath}' is missing from '{layout.RootPath}'.");
        }

        string? shell = PowerShellLocator.Find(launch.Shell);
        if (shell is null)
        {
            return Result<(string, List<string>)>.Failure(
                "runner.pwsh_missing",
                "PowerShell 7 (pwsh.exe) is required to start this runtime. Install it with: winget install --id Microsoft.PowerShell");
        }

        string gameDirectory = Path.GetDirectoryName(titleExecutable ?? string.Empty) ?? string.Empty;
        RuntimeScriptFolders folders = new(root, gameDirectory, layout.DataDirectory, layout.CacheDirectory, layout.LogsDirectory);
        return Result<(string, List<string>)>.Success((shell, [.. RuntimeScriptLaunchPlanner.BuildArguments(launch, script, folders)]));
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
            // Local folder: program, cache\, logs\ and options.ini stay inside it like series-x.cmd, but the saves are the
            // shared workspace data\ (the manager points DataDirectoryPath there) so they follow the user across runtimes.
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
                matched.RuntimeId,
                matched);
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

        // Without the manager's record (tests, a bare tag) the installation is described from its folder; its
        // configuration is its own like any managed one's (config/<its folder under runtimes>/).
        LocalLarpInstallation installation = matched ?? new LocalLarpInstallation(
            runtimeTag,
            runtimeTag,
            managedRoot,
            managedExe,
            _paths.DataDirectory,
            Path.Combine(_paths.GetInstallationConfigDirectory(managedRoot, isManaged: true), "options.ini"),
            IsManaged: true);

        return new LaunchLayout(
            managedExe,
            managedRoot,
            _paths.DataDirectory,
            _paths.GetRuntimeCacheDirectory(installation.RuntimeId),
            _paths.LogsDirectory,
            installation.OptionsIniPath,
            installation.RuntimeId,
            installation);
    }

    private static async Task ApplyDeclaredOptionsAsync(
        Dictionary<string, string> env,
        string binDirectory,
        string optionsIniPath,
        CancellationToken cancellationToken)
    {
        string manifestPath = Path.Combine(binDirectory, RuntimeOptionsManifest.FileName);
        if (!File.Exists(manifestPath))
        {
            return;
        }

        Result<RuntimeOptionsManifest> manifest = RuntimeOptionsManifestParser.Parse(
            await File.ReadAllTextAsync(manifestPath, cancellationToken).ConfigureAwait(false));
        if (manifest.IsFailure)
        {
            return;
        }

        if (manifest.Value.Declares(RuntimeOptionSource.Launcher))
        {
            string launcherPath = RuntimeOptionsStore.LauncherPathOf(optionsIniPath);
            string? text = File.Exists(launcherPath) ? await File.ReadAllTextAsync(launcherPath, cancellationToken).ConfigureAwait(false) : null;
            foreach (KeyValuePair<string, string> kvp in RuntimeLauncherSwitches.Build(RuntimeOptionFiles.ReadLauncher(text)))
            {
                env[kvp.Key] = kvp.Value;
            }
        }

        string controlsPath = RuntimeOptionsStore.ControlsPathOf(optionsIniPath);
        if (manifest.Value.Declares(RuntimeOptionSource.Controls) && File.Exists(controlsPath))
        {
            env["LARP_CONTROLS_INI"] = controlsPath;
        }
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
        string RuntimeId,
        LocalLarpInstallation Installation);
}
