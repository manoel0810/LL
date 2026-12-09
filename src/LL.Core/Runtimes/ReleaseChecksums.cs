using System.Text.RegularExpressions;

namespace LL.Core.Runtimes;

/// <summary>
/// Reads SHA-256 digests published next to a release: <c>SHA256SUMS</c>-style files (<c>&lt;hash&gt;  &lt;file&gt;</c>,
/// <c>&lt;hash&gt; *&lt;file&gt;</c>) and the tables release notes carry (<c>&lt;file&gt;   &lt;HASH&gt;</c>, Markdown rows,
/// backticks), in either order and either case.
/// </summary>
public static partial class ReleaseChecksums
{
    /// <summary>Maps file name (case-insensitive) to lower-case hex digest. Lines without exactly one digest are ignored.</summary>
    public static IReadOnlyDictionary<string, string> Parse(string? text)
    {
        Dictionary<string, string> digests = new(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text))
        {
            return digests;
        }

        foreach (string line in text.Split('\n'))
        {
            MatchCollection hashes = DigestRegex().Matches(line);
            if (hashes.Count != 1)
            {
                continue;
            }

            string rest = line.Remove(hashes[0].Index, hashes[0].Length);
            string? file = rest
                .Split([' ', '\t', '\r', '|', '`'], StringSplitOptions.RemoveEmptyEntries)
                .Select(static token => token.TrimStart('*'))
                .FirstOrDefault(static token => token.Length > 0);

            if (file is not null)
            {
                digests[file] = hashes[0].Value.ToLowerInvariant();
            }
        }

        return digests;
    }

    /// <summary>Lower-case hex digest from <c>abc…</c> or GitHub's <c>sha256:abc…</c>; <see langword="null"/> when it is not a SHA-256.</summary>
    public static string? Normalize(string? digest)
    {
        if (string.IsNullOrWhiteSpace(digest))
        {
            return null;
        }

        string value = digest.Trim();
        if (value.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            value = value["sha256:".Length..];
        }

        return value.Length == 64 && value.All(char.IsAsciiHexDigit) ? value.ToLowerInvariant() : null;
    }

    [GeneratedRegex(@"(?<![0-9A-Fa-f])[0-9A-Fa-f]{64}(?![0-9A-Fa-f])", RegexOptions.CultureInvariant)]
    private static partial Regex DigestRegex();
}
