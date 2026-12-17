using LL.Core.Common;
using LL.Core.Updates;

namespace LL.Core.Runtimes;

/// <summary>
/// A package published as numbered parts that are joined byte for byte (<c>&lt;name&gt;.001</c>, <c>.002</c>, ...), as
/// VIctory Bogdy publishes its zip. The parts must run from <c>.001</c> without a gap.
/// </summary>
public static class SplitArchiveParts
{
    /// <summary>The most parts LL joins (three digits).</summary>
    public const int MaxParts = 999;

    /// <summary>The joined file's name for a first part (<c>x.zip.001</c> → <c>x.zip</c>); null for any other name.</summary>
    public static string? JoinedName(string assetName)
    {
        ArgumentNullException.ThrowIfNull(assetName);
        return assetName.Length > 4 && assetName.EndsWith(".001", StringComparison.Ordinal)
            ? assetName[..^4]
            : null;
    }

    /// <summary>Every part of the file <paramref name="firstPart"/> starts, in order.</summary>
    public static Result<IReadOnlyList<ReleaseAssetInfo>> Collect(LarpReleaseInfo release, ReleaseAssetInfo firstPart)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(firstPart);

        string? joined = JoinedName(firstPart.Name);
        if (joined is null)
        {
            return Result<IReadOnlyList<ReleaseAssetInfo>>.Failure(
                "runtime.split_parts_invalid",
                $"'{firstPart.Name}' is not the first part of a split package.");
        }

        Dictionary<int, ReleaseAssetInfo> numbered = [];
        foreach (ReleaseAssetInfo asset in release.Assets)
        {
            if (asset.Name.Length == joined.Length + 4
                && asset.Name.StartsWith(joined + ".", StringComparison.Ordinal)
                && int.TryParse(asset.Name.AsSpan(joined.Length + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int index)
                && index >= 1)
            {
                if (!numbered.TryAdd(index, asset))
                {
                    return Result<IReadOnlyList<ReleaseAssetInfo>>.Failure(
                        "runtime.split_parts_invalid",
                        $"Release '{release.TagName}' lists part {asset.Name} twice.");
                }
            }
        }

        List<ReleaseAssetInfo> parts = [];
        for (int i = 1; numbered.TryGetValue(i, out ReleaseAssetInfo? part); i++)
        {
            parts.Add(part);
        }

        if (parts.Count != numbered.Count)
        {
            int missing = parts.Count + 1;
            return Result<IReadOnlyList<ReleaseAssetInfo>>.Failure(
                "runtime.split_parts_invalid",
                $"Release '{release.TagName}' is missing part {joined}.{missing:000} of its split package.");
        }

        if (parts.Count > MaxParts)
        {
            return Result<IReadOnlyList<ReleaseAssetInfo>>.Failure(
                "runtime.split_parts_invalid",
                $"Release '{release.TagName}' splits {joined} into more than {MaxParts} parts.");
        }

        return Result<IReadOnlyList<ReleaseAssetInfo>>.Success(parts);
    }
}
