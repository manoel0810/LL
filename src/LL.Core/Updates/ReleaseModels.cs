using LL.Core.Runtimes;

namespace LL.Core.Updates;

/// <summary>
/// Downloadable release asset metadata from GitHub Releases.
/// </summary>
public sealed record ReleaseAssetInfo(
    string Name,
    long SizeBytes,
    string DownloadUrl,
    string? Sha256Digest = null);

/// <summary>
/// Structured representation of a GitHub release for a <c>larp</c> runtime or <c>LL</c>.
/// <see cref="RuntimeId"/> says which catalog runtime published it (<c>larp-amd</c> for existing callers).
/// </summary>
public sealed record LarpReleaseInfo(
    string TagName,
    string Title,
    DateTimeOffset PublishedAt,
    string BodyMarkdown,
    IReadOnlyList<ReleaseAssetInfo> Assets,
    bool IsPrerelease = false,
    string RuntimeId = RuntimeIds.LarpAmd);

/// <summary>
/// A categorized bullet list extracted from release notes markdown.
/// </summary>
public sealed record ChangelogSection(string Heading, IReadOnlyList<string> Items);

/// <summary>
/// Actionable metadata extracted from a runtime changelog body. <see cref="CacheImpactSummary"/> is the release
/// notes' own sentence about the impact (e.g. "pipelines for 711 of 1,110 programs") when one was found.
/// </summary>
public sealed record ChangelogAnalysis(
    ShaderCacheImpact CacheImpact,
    bool SuggestsWaveLanesReset,
    IReadOnlyList<ChangelogSection> Sections,
    string? CacheImpactSummary = null)
{
    /// <summary>True when the first start after installing rebuilds some or all shaders.</summary>
    public bool RequiresShaderRecompile => CacheImpact is ShaderCacheImpact.Partial or ShaderCacheImpact.Full;
}
