using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Hardware;
using LL.Core.Runtimes;
using LL.Core.Security;
using LL.Core.Updates;

namespace LL.Core.Abstractions;

/// <summary>
/// Probes host OS, CPU, memory, and GPU details without throwing on non-Windows systems.
/// </summary>
public interface IHardwareDetector
{
    public Task<Result<HardwareProfile>> DetectAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Reads and writes INI configuration files safely on disk.
/// </summary>
public interface IConfigSerializer
{
    public Task<Result<IniDocument>> LoadAsync(string filePath, CancellationToken cancellationToken = default);

    public Task<Result> SaveAsync(string filePath, IniDocument document, CancellationToken cancellationToken = default);
}

/// <summary>Resetting LL to a clean install, keeping only the saves and their backups (see <see cref="Maintenance.WorkspaceReset"/>).</summary>
public interface IWorkspaceResetService
{
    /// <summary>Backs the saves up, then leaves the reset for the next start. Nothing is removed yet.</summary>
    public Task<Result> RequestAsync(CancellationToken cancellationToken = default);

    /// <summary>Starts a new LL, which carries out the pending reset once this one has exited.</summary>
    public Result StartNewInstance();
}

/// <summary>
/// Keeps each installation's configuration (runtime + version) apart: see <see cref="RuntimeConfigIsolation"/>.
/// </summary>
public interface IRuntimeConfigStore
{
    /// <summary>The installation's own configuration folder.</summary>
    public string GetConfigDirectory(LocalLarpInstallation installation);

    /// <summary>
    /// Makes sure the installation has its configuration: a missing file starts as a copy of the newest one of the
    /// same runtime (never of another runtime). The first time ever, the shared title files become the installation's.
    /// </summary>
    public Task<Result> EnsureAsync(LocalLarpInstallation installation, CancellationToken cancellationToken = default);

    /// <summary>Before a session: takes back the previous owner's changed title files, then puts this installation's in place.</summary>
    public Task<Result> SwapInAsync(LocalLarpInstallation installation, CancellationToken cancellationToken = default);

    /// <summary>After a session: takes the title files the game changed back to their installation.</summary>
    public Task<Result> SwapOutAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Reads and writes the options a runtime's own launcher declares (<c>launcher-options.json</c> beside its executable)
/// in the files the runtime reads them from: the title's <c>settings.ini</c> in the data folder, and <c>options.ini</c>,
/// <c>controls.ini</c> and <c>launcher.ini</c> together in the installation's options folder.
/// </summary>
public interface IRuntimeOptionsStore
{
    /// <summary>The installation's declared options; null when its runtime ships no manifest.</summary>
    public Task<Result<RuntimeOptionsSnapshot?>> LoadAsync(LocalLarpInstallation installation, CancellationToken cancellationToken = default);

    /// <summary>Writes changed values, keyed by option id (<c>source:key</c>), keeping every other line of each file.</summary>
    public Task<Result> SaveAsync(LocalLarpInstallation installation, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken = default);
}

/// <summary>
/// Manages versioned <c>larp</c> installations and user-selected external local installations
/// while preserving user <c>data/</c> saves and settings.
/// </summary>
public interface ILarpRuntimeManager
{
    public Task<Result<IReadOnlyList<string>>> GetInstalledTagsAsync(CancellationToken cancellationToken = default);

    public Task<Result<string?>> GetActiveTagAsync(CancellationToken cancellationToken = default);

    public Task<Result> ActivateTagAsync(string tagName, CancellationToken cancellationToken = default);

    public Task<Result<IReadOnlyList<LocalLarpInstallation>>> GetInstallationsAsync(CancellationToken cancellationToken = default);

    public Task<Result<LocalLarpInstallation?>> GetActiveInstallationAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves are shared by every installation. While the shared <c>data/</c> has no saves yet, copies the newest saves
    /// found in a registered local folder's own <c>data/</c> into it (never its <c>cache/</c>); the local folder is not
    /// changed. Null when nothing was copied.
    /// </summary>
    public Task<Result<AdoptedLocalSaves?>> AdoptLocalSavesAsync(CancellationToken cancellationToken = default);

    /// <summary>Bytes the installation's program and its shader cache take on disk (see <see cref="InstallationDiskUsage"/>).</summary>
    public Task<Result<InstallationDiskUsage>> GetInstallationDiskUsageAsync(LocalLarpInstallation installation, CancellationToken cancellationToken = default);

    public Task<Result<LocalLarpInstallation>> RegisterExternalInstallationAsync(
        string rootDirectoryPath,
        CancellationToken cancellationToken = default);

    public Task<Result> RemoveExternalInstallationAsync(
        string installationId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Startup integrity check: unregisters external installations whose folder or <c>larp.exe</c> vanished and
    /// clears an active pointer that targets a missing runtime. Never deletes files or the user's <c>data/</c>.
    /// </summary>
    public Task<Result<IReadOnlyList<MissingLarpInstallation>>> PruneMissingInstallationsAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes an installation. Managed runtimes have their <c>runtimes/larp/&lt;tag&gt;/</c> folder deleted; local
    /// folders are only unregistered (LL does not own them). <paramref name="deleteData"/> also deletes the saves and
    /// settings folder (<c>data/</c>) the installation uses. Deleted folders go to the Recycle Bin on Windows.
    /// </summary>
    public Task<Result> DeleteInstallationAsync(
        string installationId,
        bool deleteData,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Fetches and installs runtime releases with SHA-256 verification. The tag-only overloads are the legacy
/// <c>larp-amd</c> flow (<c>runtimes/larp/&lt;tag&gt;/</c>); the runtime-aware ones work for any catalog runtime.
/// </summary>
public interface ILarpUpdateService
{
    public Task<Result<IReadOnlyList<LarpReleaseInfo>>> FetchReleasesAsync(CancellationToken cancellationToken = default);

    public Task<Result<string>> InstallReleaseAsync(
        LarpReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>All releases of <paramref name="runtime"/>'s repository, stamped with its id. Filter per channel with <see cref="RuntimeReleaseMatcher"/>.</summary>
    public Task<Result<IReadOnlyList<LarpReleaseInfo>>> FetchReleasesAsync(
        RuntimeManifest runtime,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Downloads the channel's FULL or UPDATE package, requires a SHA-256 that every published source agrees on, and
    /// installs it into <c>runtimes/&lt;runtime&gt;/[&lt;channel&gt;/]&lt;tag&gt;/</c> (or over the base installation for an
    /// in-place update), keeping the user's files (<see cref="RuntimeUpdatePolicy"/>). Activates the result.
    /// </summary>
    public Task<Result<RuntimeInstallOutcome>> InstallReleaseAsync(
        RuntimeInstallRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>A catalog file that could not be used; the rest of the catalog still loads.</summary>
public sealed record RuntimeCatalogIssue(string FilePath, string Message);

/// <summary>The merged catalog plus the files that were skipped and why.</summary>
public sealed record RuntimeCatalogLoadReport(RuntimeCatalog Catalog, IReadOnlyList<RuntimeCatalogIssue> Issues);

/// <summary>
/// Loads the runtime catalog: bundled <c>&lt;AppDir&gt;/runtimes-catalog/*.json</c> merged with the user's
/// <c>&lt;Workspace&gt;/runtimes-catalog/*.json</c> (same id replaces). Invalid files are reported, never fatal.
/// </summary>
public interface IRuntimeCatalogService
{
    /// <summary>The catalog, loaded on first use and cached.</summary>
    public Task<RuntimeCatalogLoadReport> GetCatalogAsync(CancellationToken cancellationToken = default);

    /// <summary>Reads the catalog folders again (after the user adds or edits a file).</summary>
    public Task<RuntimeCatalogLoadReport> ReloadAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Checks and applies self-updates for the LL launcher.
/// </summary>
public interface ISelfUpdateService
{
    public Task<Result<LarpReleaseInfo?>> CheckForUpdateAsync(
        Version currentVersion,
        CancellationToken cancellationToken = default);

    /// <summary>Downloads, verifies and unpacks the release for this platform; returns the staged payload directory.</summary>
    public Task<Result<string>> StageUpdateAsync(
        LarpReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts a detached helper that waits for this process to exit, copies the staged payload over the
    /// install directory and relaunches LL. The caller must shut the app down right after a success.
    /// </summary>
    public Result LaunchInstaller(string stagedPayloadDirectory);
}

/// <summary>
/// Executes <c>larp.exe</c> (natively on Windows or via configured compatibility wrapper on macOS/Linux).
/// </summary>
/// <summary>Result of a finished <c>larp.exe</c> session: exit code, where its output was logged, and the last error line.</summary>
public sealed record LarpRunOutcome(int ExitCode, string? LogFilePath = null, string? LastErrorLine = null);

public interface ILarpProcessRunner
{
    /// <param name="outputLog">Receives every stdout/stderr line while larp runs.</param>
    /// <param name="processStarted">Receives the OS process ID as soon as larp has started.</param>
    public Task<Result<LarpRunOutcome>> RunAsync(
        string runtimeTag,
        LarpInvocationPlan invocationPlan,
        IProgress<string>? outputLog = null,
        IProgress<int>? processStarted = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Asks a running larp process to close the way the user would (window close on Windows, SIGTERM elsewhere),
    /// so the game can shut down cleanly instead of being killed. Returns as soon as the request was sent.
    /// Fails with <c>runner.close_unsupported</c> when there is no window to close.
    /// </summary>
    public Task<Result> RequestCloseAsync(int processId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Packages sanitized logs and INI files into a shareable diagnostic archive with usernames redacted.
/// </summary>
public interface ILogBundler
{
    public Task<Result<string>> CreateSanitizedBundleAsync(
        string outputDirectory,
        CancellationToken cancellationToken = default);
}

/// <summary>Computes file digests (used to check the title executable's authenticity).</summary>
public interface IFileHasher
{
    /// <returns>Lower-case hex SHA-256, or <c>hash.file_not_found</c> / <c>hash.read_failed</c>.</returns>
    public Task<Result<string>> ComputeSha256Async(string filePath, CancellationToken cancellationToken = default);
}

/// <summary>Validates all game files against the expected SHA-256 manifest with byte-weighted progress.</summary>
public interface IGameIntegrityService
{
    public Task<Result<GameIntegrityManifest>> LoadManifestAsync(CancellationToken cancellationToken = default);

    public Task<Result<GameIntegrityReport>> VerifyAsync(
        string gamePath,
        IProgress<GameIntegrityProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Persists user preferences (theme, language, paths, and <see cref="LaunchProfile"/>) across sessions.
/// </summary>
public interface IUserSettingsStore
{
    public Task<Result<UserSettings>> LoadAsync(CancellationToken cancellationToken = default);

    public Task<Result> SaveAsync(UserSettings settings, CancellationToken cancellationToken = default);
}

/// <summary>
/// Abstracts OS-specific shell interactions (pickers, URLs, revealing folders, OS theme preference).
/// </summary>
public interface IPlatformShell
{
    public Task<Result> OpenUrlAsync(string url, CancellationToken cancellationToken = default);

    public Task<Result> RevealPathAsync(string path, CancellationToken cancellationToken = default);
}

public sealed record RuntimeCatalogSyncOutcome(
    int UpdatedFiles,
    int UnchangedFiles,
    IReadOnlyList<string> SkippedFiles);

public interface IRuntimeCatalogSyncService
{
    public Task<Result<RuntimeCatalogSyncOutcome>> SyncAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Discovers, verifies, installs, and launches the Beyound Larp successor application.
/// </summary>
public interface ISuccessorInstallerService
{
    public string FallbackReleaseUrl { get; }

    public Task<Result<SuccessorReleaseInfo>> FetchLatestReleaseAsync(
        CancellationToken cancellationToken = default);

    public Task<Result<SuccessorInstallOutcome>> DownloadAndInstallAsync(
        SuccessorReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);

    public Result LaunchInstalled(string executablePath);
}
