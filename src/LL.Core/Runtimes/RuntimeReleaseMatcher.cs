using LL.Core.Common;
using LL.Core.Updates;

namespace LL.Core.Runtimes;

/// <summary>The package to download for a release and channel, plus the file that holds its SHA-256 (if any).</summary>
public sealed record RuntimeAssetSelection(
    ReleaseAssetInfo Package,
    RuntimeInstallMode Mode,
    ReleaseAssetInfo? ChecksumAsset);

/// <summary>Manifest-driven release filtering and asset choice shared by every adapter family.</summary>
public static class RuntimeReleaseMatcher
{
    /// <summary>
    /// A release belongs to a channel when its tag passes the channel's include/exclude patterns and it carries a
    /// <c>FULL</c> or <c>UPDATE</c> asset for it. Prereleases (RCs) count only when asked for.
    /// </summary>
    public static bool IsInChannel(RuntimeChannelSpec channel, LarpReleaseInfo release, bool includePrereleases)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(release);

        if (release.IsPrerelease && !includePrereleases)
        {
            return false;
        }

        if (channel.TagIncludeRegex is { } include && !RuntimePatterns.IsMatch(include, release.TagName))
        {
            return false;
        }

        if (channel.TagExcludeRegex is { } exclude && RuntimePatterns.IsMatch(exclude, release.TagName))
        {
            return false;
        }

        return release.Assets.Any(a =>
            RuntimePatterns.IsMatch(channel.FullAssetPattern, a.Name) || RuntimePatterns.IsMatch(channel.UpdateAssetPattern, a.Name));
    }

    /// <summary>Releases of the channel, newest first.</summary>
    public static IReadOnlyList<LarpReleaseInfo> FilterForChannel(
        RuntimeChannelSpec channel,
        IEnumerable<LarpReleaseInfo> releases,
        bool includePrereleases) =>
        [.. releases
            .Where(r => IsInChannel(channel, r, includePrereleases))
            .OrderByDescending(static r => r.PublishedAt)];

    /// <summary>
    /// Picks exactly one asset for the mode. Zero or several matches fail: guessing could install another GPU's
    /// build or an <c>UPDATE</c> without its base.
    /// </summary>
    public static Result<RuntimeAssetSelection> SelectAssets(RuntimeChannelSpec channel, LarpReleaseInfo release, RuntimeInstallMode mode)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(release);

        string? pattern = mode == RuntimeInstallMode.Full ? channel.FullAssetPattern : channel.UpdateAssetPattern;
        if (pattern is null)
        {
            return Result<RuntimeAssetSelection>.Failure(
                "runtime.update_not_offered",
                $"Channel '{channel.Id}' does not publish incremental UPDATE packages.");
        }

        ReleaseAssetInfo[] matches = [.. release.Assets.Where(a => RuntimePatterns.IsMatch(pattern, a.Name))];
        return matches.Length switch
        {
            1 => Result<RuntimeAssetSelection>.Success(new RuntimeAssetSelection(matches[0], mode, FindChecksumAsset(channel, release, matches[0]))),
            0 => Result<RuntimeAssetSelection>.Failure(
                "runtime.asset_not_found",
                $"Release '{release.TagName}' has no {ModeLabel(mode)} package for channel '{channel.Id}'."),
            _ => Result<RuntimeAssetSelection>.Failure(
                "runtime.asset_ambiguous",
                $"Release '{release.TagName}' has several {ModeLabel(mode)} packages for channel '{channel.Id}': {string.Join(", ", matches.Select(static m => m.Name))}.")
        };
    }

    /// <summary>The channel's checksum file (e.g. <c>SHA256SUMS.txt</c>), else a sibling <c>&lt;asset&gt;.sha256</c>.</summary>
    public static ReleaseAssetInfo? FindChecksumAsset(RuntimeChannelSpec channel, LarpReleaseInfo release, ReleaseAssetInfo package)
    {
        foreach (string name in channel.ChecksumAssetNames)
        {
            if (release.Assets.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } listed)
            {
                return listed;
            }
        }

        return release.Assets.FirstOrDefault(a => a.Name.Equals($"{package.Name}.sha256", StringComparison.OrdinalIgnoreCase));
    }

    private static string ModeLabel(RuntimeInstallMode mode) => mode == RuntimeInstallMode.Full ? "FULL" : "UPDATE";
}
