using System.Globalization;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Localization;
using LL.Core.Runtimes;
using LL.Core.Updates;

namespace LL.App.ViewModels;

/// <summary>A runtime from the catalog as listed in a picker.</summary>
public sealed record RuntimeChoice(RuntimeManifest Manifest, string Label, bool IsDownRuntime = false)
{
    public bool IsExperimental => Manifest.IsExperimental;

    public bool IsDown => Manifest.IsDown || IsDownRuntime;
}

/// <summary>A channel of the selected runtime; <see cref="Channel"/> is null for "automatic (recommended for this hardware)".</summary>
public sealed record ChannelChoice(RuntimeChannelSpec? Channel, string Label);

/// <summary>
/// An installed runtime with the labels its badges show, the space the runtime takes (<see cref="SizeText"/>) and the
/// space of the shader cache it plays with (<see cref="ShaderCacheText"/>, hidden while there is none).
/// </summary>
public sealed record InstallationChoice(
    LocalLarpInstallation Installation,
    string RuntimeLabel,
    string? ChannelLabel,
    bool IsExperimental = false,
    InstallationDiskUsage? DiskUsage = null,
    string? SizeText = null,
    string? ShaderCacheText = null,
    string? ShaderCacheTooltip = null,
    bool IsDown = false)
{
    public bool HasSize => !string.IsNullOrEmpty(SizeText);

    public bool HasShaderCache => !string.IsNullOrEmpty(ShaderCacheText);

    public string DisplayName => Installation.DisplayName;

    public bool IsManaged => Installation.IsManaged;

    public string RootPath => Installation.RootPath;

    public bool HasChannel => !string.IsNullOrEmpty(ChannelLabel);

    public bool IsLarpCity => string.Equals(Installation.RuntimeId, RuntimeIds.LarpCity, StringComparison.OrdinalIgnoreCase);

    public bool IsLarpAmd => string.Equals(Installation.RuntimeId, RuntimeIds.LarpAmd, StringComparison.OrdinalIgnoreCase);

    public bool IsCustomRuntime => !IsLarpCity && !IsLarpAmd;
}

/// <summary>A row of the Updates "installed" list: the installation and whether it is the one Play starts.</summary>
public sealed record InstalledRow(InstallationChoice Choice, bool IsActive)
{
    public bool CanUse => !IsActive;
}

/// <summary>A release in the Updates list with what the user already has of it.</summary>
public sealed record ReleaseChoice(LarpReleaseInfo Release, string DateText, bool IsInstalled, bool IsActive, bool IsLatest)
{
    public string TagName => Release.TagName;

    public bool IsPrerelease => Release.IsPrerelease;

    /// <summary>"Instalada" only when it is not already marked "Em uso".</summary>
    public bool ShowInstalled => IsInstalled && !IsActive;
}

/// <summary>A value with its translated label, so combo boxes never show raw enum names.</summary>
public sealed record OptionChoice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Labels of catalog data: user catalogs may name keys LL has no translation for, so ids are the fallback.</summary>
public static class RuntimeText
{
    public static string TranslateOr(ILocalizationService localization, string? key, string fallback, IReadOnlyDictionary<string, string>? args = null)
    {
        ArgumentNullException.ThrowIfNull(localization);

        if (string.IsNullOrWhiteSpace(key))
        {
            return fallback;
        }

        string text = localization.Translate(key, args);
        return text.StartsWith("[missing:", StringComparison.Ordinal) ? fallback : text;
    }

    public static string Channel(ILocalizationService localization, RuntimeChannelSpec channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return TranslateOr(localization, channel.LabelKey, channel.Id);
    }

    /// <summary>Runtime and channel labels of an installation; the channel is null when unknown.</summary>
    public static InstallationChoice Describe(
        ILocalizationService localization,
        RuntimeCatalog? catalog,
        LocalLarpInstallation installation,
        InstallationDiskUsage? diskUsage = null)
    {
        ArgumentNullException.ThrowIfNull(installation);

        RuntimeManifest? runtime = catalog?.Find(installation.RuntimeId);
        RuntimeChannelSpec? channel = installation.ChannelId is { } channelId ? runtime?.FindChannel(channelId) : null;
        string? channelLabel = channel is not null
            ? Channel(localization, channel)
            : installation.ChannelId;

        // A single-channel runtime has nothing to tell apart.
        if (runtime is { Channels.Count: 1 })
        {
            channelLabel = null;
        }

        string runtimeLabel = runtime?.BadgeShort ?? installation.RuntimeId;
        bool hasCache = diskUsage is { ShaderCacheBytes: > 0 };
        return new InstallationChoice(
            installation,
            runtimeLabel,
            channelLabel,
            runtime?.IsExperimental ?? false,
            diskUsage,
            diskUsage is { } usage ? FormatSize(localization, usage.ProgramBytes) : null,
            hasCache
                ? localization.Translate("runtime.shader_cache_size", new Dictionary<string, string> { ["size"] = FormatSize(localization, diskUsage!.ShaderCacheBytes) })
                : null,
            hasCache
                ? localization.Translate(
                    diskUsage!.IsShaderCacheShared ? "runtime.shader_cache_shared_tip" : "runtime.shader_cache_local_tip",
                    new Dictionary<string, string> { ["runtime"] = runtimeLabel })
                : null,
            runtime?.IsDown ?? false);
    }

    /// <summary>Disk size in the UI language's number format (KB, MB or GB).</summary>
    public static string FormatSize(ILocalizationService localization, long bytes)
    {
        ArgumentNullException.ThrowIfNull(localization);
        CultureInfo culture;
        try
        {
            culture = CultureInfo.GetCultureInfo(localization.CurrentLocaleCode);
        }
        catch (CultureNotFoundException)
        {
            culture = CultureInfo.InvariantCulture;
        }

        const double Kb = 1024, Mb = Kb * 1024, Gb = Mb * 1024;
        return bytes switch
        {
            >= (long)Gb => (bytes / Gb).ToString("0.0", culture) + " GB",
            >= (long)Mb => (bytes / Mb).ToString("0", culture) + " MB",
            _ => Math.Ceiling(bytes / Kb).ToString("0", culture) + " KB"
        };
    }

    /// <summary>Program and shader cache sizes by installation id; installations that could not be measured are left out.</summary>
    public static async Task<IReadOnlyDictionary<string, InstallationDiskUsage>> MeasureAsync(
        ILarpRuntimeManager runtimeManager,
        IEnumerable<LocalLarpInstallation> installations,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runtimeManager);
        ArgumentNullException.ThrowIfNull(installations);

        Dictionary<string, InstallationDiskUsage> sizes = new(StringComparer.OrdinalIgnoreCase);
        foreach (LocalLarpInstallation installation in installations)
        {
            Result<InstallationDiskUsage>? size = await runtimeManager.GetInstallationDiskUsageAsync(installation, cancellationToken).ConfigureAwait(false);
            if (size is { IsSuccess: true })
            {
                sizes[installation.Id] = size.Value;
            }
        }

        return sizes;
    }
}

/// <summary>Releases of one channel, newest first, the way Updates and the wizard list them.</summary>
public static class RuntimeReleaseFilter
{
    private static readonly RuntimeAdapterRegistry Adapters = RuntimeAdapterRegistry.CreateDefault();

    public static IReadOnlyList<LarpReleaseInfo> ForChannel(
        RuntimeManifest runtime,
        RuntimeChannelSpec channel,
        IEnumerable<LarpReleaseInfo> releases,
        bool includePrereleases)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(releases);

        IRuntimeAdapter adapter = Adapters.Resolve(runtime);
        return [.. releases
            .Where(r => !r.IsPrerelease || includePrereleases)
            .Where(r => RuntimeReleaseMatcher.IsInChannel(channel, r, includePrereleases: true) ||
                        // larp-amd's older zips were named differently: its adapter takes the release's only zip.
                        (runtime.AdapterFamily == RuntimeAdapterFamily.LarpAmd && adapter.SelectAssets(runtime, channel, r, RuntimeInstallMode.Full).IsSuccess))
            .OrderByDescending(static r => r.PublishedAt)];
    }
}
