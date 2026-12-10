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
    bool IsolatesDataPerRuntime = false);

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
    bool IsExperimental = false)
{
    public RuntimeChannelSpec? FindChannel(string? channelId) =>
        channelId is null
            ? null
            : Channels.FirstOrDefault(c => string.Equals(c.Id, channelId, StringComparison.OrdinalIgnoreCase));
}
