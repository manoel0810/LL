using LL.Core.Common;
using LL.Core.Updates;

namespace LL.Core.Runtimes;

/// <summary>
/// The package to download for a release and channel, plus the file that holds its SHA-256 (if any).
/// A package published in numbered parts (VIctory Bogdy: <c>victory-bogdy-v2.5.0-...zip.001</c> to <c>.004</c>) is
/// described by <see cref="Package"/> as the joined file (its name, the parts' total size) and downloaded from
/// <see cref="Parts"/>, in order; the checksum names the joined file.
/// </summary>
public sealed record RuntimeAssetSelection(
    ReleaseAssetInfo Package,
    RuntimeInstallMode Mode,
    ReleaseAssetInfo? ChecksumAsset,
    IReadOnlyList<ReleaseAssetInfo>? Parts = null)
{
    /// <summary>What to download, in order: the package itself, or its numbered parts.</summary>
    public IReadOnlyList<ReleaseAssetInfo> Parts { get; init; } = Parts ?? [Package];

    /// <summary>True when the package is joined from several downloaded parts.</summary>
    public bool IsSplit => Parts.Count > 1;
}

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
            1 when SplitArchiveParts.JoinedName(matches[0].Name) is not null => SelectSplit(channel, release, matches[0], mode),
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

    /// <summary>A first part (<c>&lt;name&gt;.001</c>) brings every numbered part of <c>&lt;name&gt;</c> with it.</summary>
    private static Result<RuntimeAssetSelection> SelectSplit(
        RuntimeChannelSpec channel,
        LarpReleaseInfo release,
        ReleaseAssetInfo firstPart,
        RuntimeInstallMode mode)
    {
        Result<IReadOnlyList<ReleaseAssetInfo>> parts = SplitArchiveParts.Collect(release, firstPart);
        if (parts.IsFailure)
        {
            return Result<RuntimeAssetSelection>.Failure(parts.Error!);
        }

        ReleaseAssetInfo joined = new(
            SplitArchiveParts.JoinedName(firstPart.Name)!,
            parts.Value.Sum(static p => p.SizeBytes),
            firstPart.DownloadUrl);
        return Result<RuntimeAssetSelection>.Success(
            new RuntimeAssetSelection(joined, mode, FindChecksumAsset(channel, release, joined), parts.Value));
    }

    private static string ModeLabel(RuntimeInstallMode mode) => mode == RuntimeInstallMode.Full ? "FULL" : "UPDATE";
}
