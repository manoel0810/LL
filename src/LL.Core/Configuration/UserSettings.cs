using LL.Core.Runtimes;
using LL.Core.Security;

namespace LL.Core.Configuration;

public enum ThemeModePreference
{
    System = 0,
    Dark = 1,
    Light = 2
}

/// <summary>
/// Persistent launcher preferences and profile stored across sessions.
/// </summary>
public sealed record UserSettings
{
    public ThemeModePreference Theme { get; init; } = ThemeModePreference.Dark;

    public string LocaleCode { get; init; } = "pt-BR";

    public string GameExecutablePath { get; init; } = string.Empty;

    public string CompatibilityWrapperPath { get; init; } = string.Empty;

    public bool SidebarCollapsed { get; init; }

    /// <summary>True once the first-run setup wizard was finished or dismissed; it is not shown again automatically.</summary>
    public bool FirstRunWizardCompleted { get; init; }

    /// <summary>True once the user dismissed the Beyound Larp migration announcement ("don't show again").</summary>
    public bool BeyoundLarpNoticeDismissed { get; init; }

    /// <summary>
    /// Whether anonymous error reports may be sent: null until the user answers, and nothing is sent before that.
    /// </summary>
    public bool? ErrorReportsEnabled { get; init; }

    /// <summary>SHA-256 digests of unknown-source title executables the user explicitly chose to trust.</summary>
    public IReadOnlyList<string> TrustedTitleSha256 { get; init; } = [];

    /// <summary>Launch profile of the default runtime; also the fallback for runtimes without their own profile.</summary>
    public LaunchProfile Profile { get; init; } = LaunchProfile.Default;

    /// <summary>Runtime chosen in Updates and the wizard (<c>larp-amd</c> for settings from before the catalog).</summary>
    public string PreferredRuntimeId { get; init; } = RuntimeIds.LarpAmd;

    /// <summary>Channel picked per runtime id; a missing entry means "recommended for this hardware".</summary>
    public IReadOnlyDictionary<string, string> PreferredChannelByRuntime { get; init; } = new Dictionary<string, string>();

    /// <summary>Whether release candidates are listed, per runtime id (off when missing).</summary>
    public IReadOnlyDictionary<string, bool> IncludePrereleasesByRuntime { get; init; } = new Dictionary<string, bool>();

    /// <summary>Result of the most recent game-directory integrity check (timestamp + mismatches), if any.</summary>
    public GameIntegrityReport? LastGameIntegrityReport { get; init; }

    /// <summary>
    /// 1 once <see cref="MigrateLightbar"/> ran. Before it the lightbar had two modes and the stored <c>off</c> meant the
    /// game's own light on LarpCity runtimes but no light on larp-amd ones.
    /// </summary>
    public int LightbarModesVersion { get; init; }

    /// <summary>
    /// Once: a stored <c>off</c> of a runtime for which it meant the game's own light becomes <c>auto</c>, so the light
    /// stays as it was now that <c>off</c> turns it off everywhere. Elsewhere <c>off</c> was shown and meant as off.
    /// </summary>
    public UserSettings MigrateLightbar(Func<string, bool> offMeantGameLight)
    {
        ArgumentNullException.ThrowIfNull(offMeantGameLight);
        if (LightbarModesVersion >= 1)
        {
            return this;
        }

        static LaunchProfile Fix(LaunchProfile profile) =>
            string.Equals(profile.DualSenseLightbar?.Trim(), "off", StringComparison.OrdinalIgnoreCase)
                ? profile with { DualSenseLightbar = "auto" }
                : profile;

        Dictionary<string, LaunchProfile> profiles = new(ProfilesByRuntime, StringComparer.OrdinalIgnoreCase);
        foreach ((string runtimeId, LaunchProfile profile) in ProfilesByRuntime)
        {
            if (profile is not null && offMeantGameLight(runtimeId))
            {
                profiles[runtimeId] = Fix(profile);
            }
        }

        return this with { ProfilesByRuntime = profiles, LightbarModesVersion = 1 };
    }

    /// <summary>Launch profiles of runtimes other than the default one, by runtime id.</summary>
    public IReadOnlyDictionary<string, LaunchProfile> ProfilesByRuntime { get; init; } = new Dictionary<string, LaunchProfile>();

    /// <summary>
    /// The runtime's own profile, else the legacy single <see cref="Profile"/> (which is how settings saved before
    /// multi-runtime support carry over to <c>larp-amd</c>).
    /// </summary>
    public LaunchProfile ResolveProfile(string runtimeId) =>
        ProfilesByRuntime.TryGetValue(runtimeId, out LaunchProfile? profile) && profile is not null ? profile : Profile;

    /// <summary>Stores a profile for a runtime: the default runtime keeps using <see cref="Profile"/>.</summary>
    public UserSettings WithProfile(string runtimeId, LaunchProfile profile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeId);
        ArgumentNullException.ThrowIfNull(profile);

        if (string.Equals(runtimeId, RuntimeIds.LarpAmd, StringComparison.OrdinalIgnoreCase))
        {
            return this with { Profile = profile };
        }

        Dictionary<string, LaunchProfile> profiles = new(ProfilesByRuntime, StringComparer.OrdinalIgnoreCase)
        {
            [runtimeId] = profile
        };
        return this with { ProfilesByRuntime = profiles };
    }

    public static UserSettings Default => new();
}
