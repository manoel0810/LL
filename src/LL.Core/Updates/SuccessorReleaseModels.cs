using System.Globalization;

namespace LL.Core.Updates;

/// <summary>
/// Metadata for a published Beyound Larp release discovered on GitHub Releases.
/// </summary>
public sealed record SuccessorReleaseInfo(
    string TagName,
    string Version,
    string ReleaseUrl,
    string AssetName,
    string DownloadUrl,
    string? Sha256Digest,
    string? ChecksumsUrl);

/// <summary>
/// Result returned after downloading, verifying, and extracting Beyound Larp.
/// </summary>
public sealed record SuccessorInstallOutcome(
    string InstallDirectory,
    string ExecutablePath,
    string TagName,
    string Sha256);

/// <summary>
/// Pure selection and checksum-parsing logic for Beyound Larp successor releases.
/// </summary>
public static class SuccessorReleaseSelector
{
    public const string TagPrefix = "beyound-larp-v";

    public const string DefaultReleaseUrl =
        "https://github.com/manoel0810/LL/releases/tag/beyound-larp-v0.1.0";

    private const string ReleaseUrlPrefix =
        "https://github.com/manoel0810/LL/releases/tag/";

    /// <summary>
    /// Selects the highest-version <c>beyound-larp-v*</c> release matching the host platform asset.
    /// </summary>
    public static SuccessorReleaseInfo? SelectLatest(
        IReadOnlyList<LarpReleaseInfo> releases,
        bool isWindows)
    {
        ArgumentNullException.ThrowIfNull(releases);

        string expectedSuffix = isWindows ? "windows-x64.zip" : "linux-x64.tar.gz";

        SuccessorReleaseInfo? best = null;
        Version? bestVersion = null;

        foreach (LarpReleaseInfo release in releases)
        {
            if (release is null || string.IsNullOrWhiteSpace(release.TagName))
            {
                continue;
            }

            if (!release.TagName.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            ReleaseAssetInfo? asset = release.Assets.FirstOrDefault(a =>
                a.Name.EndsWith(expectedSuffix, StringComparison.OrdinalIgnoreCase));

            if (asset is null || string.IsNullOrWhiteSpace(asset.DownloadUrl))
            {
                continue;
            }

            string rawVersion = release.TagName[TagPrefix.Length..];
            if (!TryParseCoreVersion(rawVersion, out Version? parsed))
            {
                continue;
            }

            if (bestVersion is not null && parsed <= bestVersion)
            {
                continue;
            }

            ReleaseAssetInfo? sums = release.Assets.FirstOrDefault(a =>
                string.Equals(a.Name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));

            bestVersion = parsed;
            best = new SuccessorReleaseInfo(
                release.TagName,
                rawVersion,
                ReleaseUrlPrefix + release.TagName,
                asset.Name,
                asset.DownloadUrl,
                NormalizeSha256(asset.Sha256Digest),
                sums?.DownloadUrl);
        }

        return best;
    }

    /// <summary>
    /// Extracts the 64-character lowercase SHA-256 hex digest matching <paramref name="assetName"/>
    /// from a <c>SHA256SUMS.txt</c> document.
    /// </summary>
    public static string? ParseSha256Sums(string sumsText, string assetName)
    {
        if (string.IsNullOrWhiteSpace(sumsText) || string.IsNullOrWhiteSpace(assetName))
        {
            return null;
        }

        string[] lines = sumsText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (string line in lines)
        {
            string[] parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                continue;
            }

            string candidateHash = parts[0].Trim();
            string candidateFile = parts[1].Trim().TrimStart('*');
            string fileName = Path.GetFileName(candidateFile);

            bool nameMatches =
                string.Equals(candidateFile, assetName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, assetName, StringComparison.OrdinalIgnoreCase);

            if (nameMatches && IsValidSha256Hex(candidateHash))
            {
                return candidateHash.ToLowerInvariant();
            }
        }

        return null;
    }

    private static string? NormalizeSha256(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string trimmed = raw.Trim();
        if (trimmed.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed["sha256:".Length..].Trim();
        }

        return IsValidSha256Hex(trimmed) ? trimmed.ToLowerInvariant() : null;
    }

    private static bool IsValidSha256Hex(string value)
    {
        if (value.Length != 64)
        {
            return false;
        }

        foreach (char c in value)
        {
            bool isHex =
                (c >= '0' && c <= '9') ||
                (c >= 'a' && c <= 'f') ||
                (c >= 'A' && c <= 'F');
            if (!isHex)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryParseCoreVersion(string raw, out Version? version)
    {
        version = null;
        string trimmed = raw.Trim();
        int dashOrPlus = trimmed.IndexOfAny(['-', '+']);
        string core = dashOrPlus >= 0 ? trimmed[..dashOrPlus] : trimmed;
        string[] parts = core.Split('.');
        if (parts.Length < 2 || parts.Length > 4)
        {
            return false;
        }

        int[] nums = [0, 0, 0, 0];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out nums[i]))
            {
                return false;
            }
        }

        version = parts.Length == 2
            ? new Version(nums[0], nums[1], 0)
            : parts.Length == 3
                ? new Version(nums[0], nums[1], nums[2])
                : new Version(nums[0], nums[1], nums[2], nums[3]);
        return true;
    }
}
