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
/// Structured representation of a GitHub release for <c>larp</c> or <c>LL</c>.
/// </summary>
public sealed record LarpReleaseInfo(
    string TagName,
    string Title,
    DateTimeOffset PublishedAt,
    string BodyMarkdown,
    IReadOnlyList<ReleaseAssetInfo> Assets,
    bool IsPrerelease = false);

/// <summary>
/// A categorized bullet list extracted from release notes markdown.
/// </summary>
public sealed record ChangelogSection(string Heading, IReadOnlyList<string> Items);

/// <summary>
/// Actionable metadata extracted from a <c>larp-amd</c> changelog body.
/// </summary>
public sealed record ChangelogAnalysis(
    bool RequiresShaderRecompile,
    bool SuggestsWaveLanesReset,
    IReadOnlyList<ChangelogSection> Sections);
