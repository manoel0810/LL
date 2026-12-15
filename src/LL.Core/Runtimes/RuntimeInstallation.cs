using System.Text;
using LL.Core.Updates;

namespace LL.Core.Runtimes;

/// <summary>What to install: a runtime release through one of its channels, as a full package or an update over a base.</summary>
/// <param name="BaseInstallationId">For <see cref="RuntimeInstallMode.IncrementalUpdate"/>: the installation the UPDATE package goes on.</param>
/// <param name="AllowInPlaceUpdate">
/// An UPDATE over a local folder LL does not own changes that folder in place. The user has to confirm that
/// explicitly; without it the request is refused. Managed installations are never changed in place.
/// </param>
public sealed record RuntimeInstallRequest(
    RuntimeManifest Runtime,
    RuntimeChannelSpec Channel,
    LarpReleaseInfo Release,
    RuntimeInstallMode Mode = RuntimeInstallMode.Full,
    string? BaseInstallationId = null,
    bool AllowInPlaceUpdate = false,
    IProgress<string>? SetupOutput = null,
    bool ReplaceBaseInstallation = false);

/// <summary>The installed (and activated) result, the package used and the SHA-256 it was verified against.</summary>
public sealed record RuntimeInstallOutcome(LocalLarpInstallation Installation, string PackageAssetName, string VerifiedSha256);

/// <summary>
/// Metadata LL writes as <c>ll-runtime.json</c> in the root of every installation it creates, so the folder says which
/// runtime, channel and tag it holds (also read by detection when such a folder is imported).
/// </summary>
public sealed record RuntimeInstallMarker(
    string RuntimeId,
    string? ChannelId,
    string Tag,
    RuntimeInstallMode InstallMode,
    DateTimeOffset InstalledAtUtc,
    string? PackageAssetName = null,
    string? PackageSha256 = null,
    string? BaseInstallationId = null)
{
    public const string FileName = "ll-runtime.json";
}

/// <summary>
/// Ids of installations LL manages under <c>runtimes/</c>. Legacy ones are the bare tag (<c>runtimes/larp/&lt;tag&gt;/</c>);
/// new ones are the folder path below <c>runtimes/</c>: <c>&lt;runtime&gt;/&lt;tag&gt;</c>, or
/// <c>&lt;runtime&gt;/&lt;channel&gt;/&lt;tag&gt;</c> for runtimes with more than one channel.
/// </summary>
public static class ManagedInstallationIds
{
    /// <summary>Folder under <c>runtimes/</c> that holds pre-multi-runtime installations (all <c>larp-amd</c>).</summary>
    public const string LegacyFolder = "larp";

    public static string Create(RuntimeManifest runtime, RuntimeChannelSpec channel, string tag)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);

        return runtime.Channels.Count > 1
            ? $"{runtime.Id}/{channel.Id}/{ToSegment(tag)}"
            : $"{runtime.Id}/{ToSegment(tag)}";
    }

    /// <summary>
    /// Splits a new-layout id into its folder segments. Fails for legacy ids (no <c>/</c>) and for anything that could
    /// leave <c>runtimes/</c> or land in the legacy folder (<c>..</c>, empty or unsafe segments, <c>larp/...</c>).
    /// </summary>
    public static bool TryGetSegments(string? id, out IReadOnlyList<string> segments)
    {
        segments = [];
        if (string.IsNullOrWhiteSpace(id) || !id.Contains('/', StringComparison.Ordinal))
        {
            return false;
        }

        string[] parts = id.Split('/');
        if (parts.Length is < 2 or > 3
            || parts.Any(static p => p.Length == 0 || p is "." or ".." || !string.Equals(p, ToSegment(p), StringComparison.Ordinal))
            || string.Equals(parts[0], LegacyFolder, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        segments = parts;
        return true;
    }

    /// <summary>A folder-safe version of a tag: letters, digits, <c>. - _ +</c>; anything else becomes <c>_</c>.</summary>
    public static string ToSegment(string raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        StringBuilder sb = new(raw.Length);
        foreach (char c in raw.Trim())
        {
            sb.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '+' ? c : '_');
        }

        string segment = sb.ToString().TrimEnd('.');
        return segment is "" or "." or ".." ? "_" : segment;
    }
}

/// <summary>
/// What an UPDATE package may not overwrite in an existing installation: the user's saves, caches, own launch
/// settings and the files they add themselves (BYOF frame-generation/Streamline DLLs, mods).
/// </summary>
public static class RuntimeUpdatePolicy
{
    public static IReadOnlyList<string> PreservedEntries { get; } =
        ["data/", "cache/", "mods/", "mfg/", "bin/streamline/", "user.ps1", "user.env"];

    /// <summary>True when <paramref name="relativePath"/> is user state that must survive an update (when it already exists).</summary>
    public static bool IsPreserved(string relativePath, string? userOverrideFile = null)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        string path = relativePath.Replace('\\', '/').TrimStart('/');

        if (userOverrideFile is not null
            && string.Equals(path, userOverrideFile.Replace('\\', '/').TrimStart('/'), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (string entry in PreservedEntries)
        {
            bool matches = entry.EndsWith('/')
                ? path.StartsWith(entry, StringComparison.OrdinalIgnoreCase)
                  || string.Equals(path, entry.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
                : string.Equals(path, entry, StringComparison.OrdinalIgnoreCase);
            if (matches)
            {
                return true;
            }
        }

        return false;
    }
}
