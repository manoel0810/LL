using LL.Core.Hardware;

namespace LL.Core.Runtimes;

/// <summary>Well-known runtime ids. Anything else comes from a user catalog file.</summary>
public static class RuntimeIds
{
    /// <summary><c>iceboerg00/larp-amd</c>; also the id given to installs from before multi-runtime support.</summary>
    public const string LarpAmd = "larp-amd";

    /// <summary><c>larpcity/larp</c> (<c>git.larpcity.xyz</c>; formerly GitHub).</summary>
    public const string LarpCity = "larpcity";

    /// <summary><c>larpcity/larpcity-neo</c>: the experimental C++ edition of LarpCity (own <c>LarpNeo</c> folder).</summary>
    public const string LarpCityNeo = "larpcity-neo";

    /// <summary><c>skuza-oss/vodka</c>: an NVIDIA-only larp fork whose zip is completed by its own <c>scripts/get-runtimes.ps1</c>.</summary>
    public const string Vodka = "vodka";

    /// <summary><c>Androtim/MiniXS</c>: a LarpCity fork published as a bare <c>MiniXS.exe</c> that fetches its own Agility SDK.</summary>
    public const string MiniXS = "minixs";

    /// <summary>
    /// <c>victory-bogdy/victory-bogdy</c> (<c>git.victorybogdy.com</c>, formerly <c>git.gtahub.st/ByBogdy</c>): a VODKA/larp
    /// fork published as a zip in numbered parts and started by its own <c>scripts/PLAY_AMD.ps1</c> in PowerShell 7.
    /// </summary>
    public const string VictoryBogdy = "victory-bogdy";
}

/// <summary>Which adapter interprets a runtime's packages and changelogs (ADR-007, level 2).</summary>
public enum RuntimeAdapterFamily
{
    /// <summary>Fallback for community forks described only by a catalog file.</summary>
    GenericLarp = 0,
    LarpAmd = 1,
    LarpCity = 2
}

/// <summary>How much of the shader cache a release invalidates.</summary>
public enum ShaderCacheImpact
{
    Unknown = 0,
    None = 1,
    Partial = 2,
    Full = 3
}

/// <summary>A complete package (<c>FULL</c>) or one applied over a compatible installation (<c>UPDATE</c>).</summary>
public enum RuntimeInstallMode
{
    Full = 0,
    IncrementalUpdate = 1
}

/// <summary>Value type of a manifest-declared extra option.</summary>
public enum RuntimeOptionType
{
    Bool = 0,
    Enum = 1,
    Int = 2,
    String = 3
}

/// <summary>Screen where a manifest-declared extra option is shown.</summary>
public enum RuntimeOptionSection
{
    Graphics = 0,
    Controls = 1,
    Advanced = 2
}

/// <summary>Which forge publishes a runtime's releases.</summary>
public enum RuntimeSourceKind
{
    /// <summary>GitHub Releases (<c>api.github.com</c>).</summary>
    GitHub = 0,

    /// <summary>A Forgejo or Gitea server (<c>&lt;BaseUrl&gt;/api/v1</c>), e.g. LarpCity's <c>git.larpcity.xyz</c>.</summary>
    Forgejo = 1
}

/// <summary>
/// Where a runtime's releases are published: GitHub, or a Forgejo/Gitea server at <see cref="BaseUrl"/>
/// (an https origin, required for <see cref="RuntimeSourceKind.Forgejo"/>).
/// </summary>
public sealed record RuntimeSource(
    string Owner,
    string Repository,
    string? HomepageUrl = null,
    RuntimeSourceKind Kind = RuntimeSourceKind.GitHub,
    Uri? BaseUrl = null);

/// <summary>
/// One build flavour of a runtime (e.g. LarpCity <c>windows-amd</c>): which OS/GPU it targets,
/// which tags belong to it and how its <c>FULL</c> / <c>UPDATE</c> assets are named.
/// </summary>
public sealed record RuntimeChannelSpec(
    string Id,
    string LabelKey,
    IReadOnlyList<HostOs> OperatingSystems,
    IReadOnlyList<GpuVendor> GpuVendors,
    string FullAssetPattern,
    string? UpdateAssetPattern = null,
    IReadOnlyList<string>? ChecksumAssetNames = null,
    string? TagIncludeRegex = null,
    string? TagExcludeRegex = null)
{
    public IReadOnlyList<string> ChecksumAssetNames { get; init; } = ChecksumAssetNames ?? [];
}

/// <summary>Files that make an extracted folder a valid installation of the runtime.</summary>
public sealed record RuntimePackageLayout(
    IReadOnlyList<string> ExecutableRelativePaths,
    IReadOnlyList<string> RequiredDirectories,
    IReadOnlyList<string> MetadataFilesAny,
    string? UserOverrideFile = null,
    bool IsolatesCachePerRuntime = true,
    RuntimeSetupStep? Setup = null,
    RuntimeLaunchScript? Launch = null);

/// <summary>
/// A script the package ships to fetch what its zip leaves out (VODKA's <c>scripts/get-runtimes.ps1</c> downloads the
/// Direct3D 12 Agility SDK, DLSS, FSR... with pinned SHA-256). LL runs it on Windows after installing and again before a
/// launch while any of <see cref="CompletedWhenFilesExist"/> is missing. An argument that is exactly
/// <see cref="InstallDirectoryToken"/> becomes the installation folder (Windows PowerShell 5.1 leaves
/// <c>$PSScriptRoot</c> empty in a script's parameter defaults, so VODKA's script needs <c>-Destination</c>).
/// <see cref="ScriptRelativePath"/> may instead be one of the package's own executables, run directly with the
/// arguments (MiniXS: <c>MiniXS.exe get-d3d12</c>).
/// </summary>
public sealed record RuntimeSetupStep(
    string ScriptRelativePath,
    IReadOnlyList<string> Arguments,
    IReadOnlyList<string> CompletedWhenFilesExist)
{
    public const string InstallDirectoryToken = "{installDir}";

    /// <summary>True when the step runs a program of the package rather than a PowerShell script.</summary>
    public bool RunsProgram => ScriptRelativePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
}

/// <summary>The PowerShell a package's start script runs in.</summary>
public enum RuntimeScriptShell
{
    /// <summary>PowerShell 7 (<c>pwsh.exe</c>), which the user installs; VIctory Bogdy's scripts need it.</summary>
    PowerShell7 = 0,

    /// <summary>Windows PowerShell 5.1 (<c>powershell.exe</c>), part of Windows.</summary>
    WindowsPowerShell = 1
}

/// <summary>
/// A package that is started by its own script rather than by LL calling its program (VIctory Bogdy:
/// <c>scripts/PLAY_AMD.ps1</c>, which sets the engine's <c>BOGDY_*</c> switches for the graphics card and then runs
/// <c>victory-amd.exe run ... --execute</c>). LL runs the script, from a package whose SHA-256 it verified, with the
/// installation as working folder and <see cref="Arguments"/> after <c>-File &lt;script&gt;</c>. An argument that is
/// exactly one of the tokens becomes that folder: the game's, the shared saves, the runtime's shader cache, LL's logs
/// or the installation itself.
/// </summary>
public sealed record RuntimeLaunchScript(
    string ScriptRelativePath,
    IReadOnlyList<string> Arguments,
    RuntimeScriptShell Shell = RuntimeScriptShell.PowerShell7)
{
    public const string GameDirectoryToken = "{gameDir}";
    public const string DataDirectoryToken = "{dataDir}";
    public const string CacheDirectoryToken = "{cacheDir}";
    public const string LogsDirectoryToken = "{logsDir}";
    public const string InstallDirectoryToken = RuntimeSetupStep.InstallDirectoryToken;

    /// <summary>Every token an argument may be.</summary>
    public static IReadOnlyList<string> Tokens { get; } =
        [GameDirectoryToken, DataDirectoryToken, CacheDirectoryToken, LogsDirectoryToken, InstallDirectoryToken];
}

/// <summary>How to recognise a local folder of this runtime that the user imported.</summary>
public sealed record RuntimeDetectionSignatures(
    int Priority,
    IReadOnlyList<string> MarkerFilesAny,
    string? BuildTextRegex = null,
    string? TagRegexFromFolder = null);

/// <summary>
/// How to read the shader cache impact from release notes. <see cref="ImpactScopeRegex"/> picks the line that
/// states the impact (e.g. a TL;DR bullet) and <see cref="ImpactSectionHeadingRegex"/> a section whose first line
/// does; the full/partial/none patterns are then tested only on that scope, in that order.
/// </summary>
public sealed record RuntimeChangelogRules(
    string? ImpactScopeRegex = null,
    string? ImpactSectionHeadingRegex = null,
    string? FullRegex = null,
    string? PartialRegex = null,
    string? NoneRegex = null,
    string? WaveLanesResetRegex = null);

/// <summary>Optional runtime features the UI and adapters may rely on.</summary>
public sealed record RuntimeCapabilities
{
    public bool SupportsCardBudgetFlag { get; init; }
    public bool SupportsLangFlag { get; init; }
    public bool SupportsIncrementalUpdate { get; init; }
    public bool SupportsNvProfilePathCheck { get; init; }
    public bool SupportsUserEnvFile { get; init; }
    public bool SupportsLinuxNativeWrapper { get; init; }
    public bool SupportsDittoSrUpscaler { get; init; }
    public bool SupportsReflexModes { get; init; }
    public bool SupportsFrameGenMultiplier { get; init; }
    public bool SupportsDualSenseTouchpad { get; init; }
    public bool SupportsDualSenseHaptics { get; init; }

    /// <summary>
    /// <c>LARP_MFG_UNLOCKER</c> is the DLL to load (VODKA), not an on/off switch: LL passes
    /// <c>mfg/MFGUnlocker.dll</c> beside the program (or the user's own DLL) when the unlocker is on, and nothing when off.
    /// </summary>
    public bool MfgUnlockerTakesDllPath { get; init; }

    public static RuntimeCapabilities None { get; } = new();
}

/// <summary>A <c>LARP_*</c> variable a runtime exposes beyond LL's built-in settings, rendered from the manifest.</summary>
public sealed record RuntimeExtraOption(
    string Key,
    RuntimeOptionType Type,
    RuntimeOptionSection Section,
    string DefaultValue,
    string LabelKey,
    IReadOnlyList<string>? AllowedValues = null,
    IReadOnlyList<GpuVendor>? GpuVendors = null,
    IReadOnlyList<HostOs>? OperatingSystems = null);

/// <summary>A runtime described by <c>runtimes-catalog/&lt;id&gt;.json</c> (bundled with LL or added by the user).</summary>
public sealed record RuntimeManifest(
    int SchemaVersion,
    string Id,
    string DisplayName,
    string BadgeShort,
    RuntimeAdapterFamily AdapterFamily,
    RuntimeSource Source,
    IReadOnlyList<RuntimeChannelSpec> Channels,
    RuntimePackageLayout PackageLayout,
    RuntimeDetectionSignatures DetectionSignatures,
    RuntimeChangelogRules ChangelogRules,
    RuntimeCapabilities Capabilities,
    IReadOnlyList<RuntimeExtraOption> ExtraOptions,
    string? AccentToken = null,
    bool IsBuiltIn = false,
    bool IsExperimental = false,
    IReadOnlyList<string>? UnreadEnvironment = null,
    bool IsDown = false)
{
    /// <summary>
    /// <c>LARP_*</c> variables of LL's own settings this runtime does not read (manifest <c>unreadEnvironment</c>):
    /// LL does not pass them and hides the settings that only set them.
    /// </summary>
    public bool Reads(string variable) =>
        UnreadEnvironment is null || !UnreadEnvironment.Contains(variable, StringComparer.Ordinal);

    public RuntimeChannelSpec? FindChannel(string? channelId) =>
        channelId is null
            ? null
            : Channels.FirstOrDefault(c => string.Equals(c.Id, channelId, StringComparison.OrdinalIgnoreCase));
}
