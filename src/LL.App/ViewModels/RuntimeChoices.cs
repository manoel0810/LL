using LL.Core.Localization;
using LL.Core.Runtimes;
using LL.Core.Updates;

namespace LL.App.ViewModels;

/// <summary>A runtime from the catalog as listed in a picker.</summary>
public sealed record RuntimeChoice(RuntimeManifest Manifest, string Label)
{
    public bool IsExperimental => Manifest.IsExperimental;
}

/// <summary>A channel of the selected runtime; <see cref="Channel"/> is null for "automatic (recommended for this hardware)".</summary>
public sealed record ChannelChoice(RuntimeChannelSpec? Channel, string Label);

/// <summary>An installed runtime with the labels its badges show.</summary>
public sealed record InstallationChoice(LocalLarpInstallation Installation, string RuntimeLabel, string? ChannelLabel, bool IsExperimental = false)
{
    public string DisplayName => Installation.DisplayName;

    public bool IsManaged => Installation.IsManaged;

    public string RootPath => Installation.RootPath;

    public bool HasChannel => !string.IsNullOrEmpty(ChannelLabel);

    public bool IsLarpCity => string.Equals(Installation.RuntimeId, RuntimeIds.LarpCity, StringComparison.OrdinalIgnoreCase);

    public bool IsLarpAmd => string.Equals(Installation.RuntimeId, RuntimeIds.LarpAmd, StringComparison.OrdinalIgnoreCase);

    public bool IsCustomRuntime => !IsLarpCity && !IsLarpAmd;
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
    public static InstallationChoice Describe(ILocalizationService localization, RuntimeCatalog? catalog, LocalLarpInstallation installation)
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

        return new InstallationChoice(installation, runtime?.BadgeShort ?? installation.RuntimeId, channelLabel, runtime?.IsExperimental ?? false);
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
