using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Hardware;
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
}

/// <summary>
/// Fetches and installs <c>larp-amd</c> runtime releases with SHA-256 verification.
/// </summary>
public interface ILarpUpdateService
{
    public Task<Result<IReadOnlyList<LarpReleaseInfo>>> FetchReleasesAsync(CancellationToken cancellationToken = default);

    public Task<Result<string>> InstallReleaseAsync(
        LarpReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Checks and applies self-updates for the LL launcher.
/// </summary>
public interface ISelfUpdateService
{
    public Task<Result<LarpReleaseInfo?>> CheckForUpdateAsync(
        Version currentVersion,
        CancellationToken cancellationToken = default);

    public Task<Result> ApplyUpdateAsync(
        LarpReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Executes <c>larp.exe</c> (natively on Windows or via configured compatibility wrapper on macOS/Linux).
/// </summary>
public interface ILarpProcessRunner
{
    public Task<Result<int>> RunAsync(
        string runtimeTag,
        LarpInvocationPlan invocationPlan,
        IProgress<string>? outputLog = null,
        CancellationToken cancellationToken = default);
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
