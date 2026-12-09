using LL.Core.Runtimes;

namespace LL.Core.Updates;

/// <summary>
/// Parses GitHub Release markdown notes into structured sections and upgrade alerts. <see cref="Analyze"/> uses the
/// <c>iceboerg00/larp-amd</c> rules; catalog runtimes go through <see cref="RuntimeChangelogAnalyzer"/>.
/// </summary>
public static class ChangelogParser
{
    /// <summary>The <c>larp-amd</c> rules; kept identical to <c>runtimes-catalog/larp-amd.json</c> (checked by a test).</summary>
    public static RuntimeChangelogRules LarpAmdRules { get; } = new(
        ImpactScopeRegex: @"shader\s+recompile\**\s*:",
        FullRegex: @"recompile\**\s*:\s*\**\s*yes",
        NoneRegex: @"recompile\**\s*:\s*\**\s*no\b",
        WaveLanesResetRegex: @"wave_lanes\s*=\s*32.*?back\s+to\s+[`""']?(default|auto)[`""']?");

    public static ChangelogAnalysis Analyze(string? markdown) =>
        RuntimeChangelogAnalyzer.Analyze(LarpAmdRules, markdown);

    /// <summary>Groups <c>- </c>/<c>* </c> bullets under their nearest <c>##</c> heading ("Highlights" before any).</summary>
    public static IReadOnlyList<ChangelogSection> ParseSections(string? markdown)
    {
        List<ChangelogSection> sections = [];
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return sections;
        }

        string? currentHeading = null;
        List<string> currentItems = [];

        foreach (string rawLine in SplitLines(markdown))
        {
            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            if (trimmed.StartsWith("##", StringComparison.Ordinal))
            {
                FlushSection(sections, currentHeading, currentItems);
                currentHeading = trimmed.TrimStart('#').Trim();
                currentItems = [];
                continue;
            }

            if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                currentHeading ??= "Highlights";
                currentItems.Add(trimmed[2..].Trim());
            }
        }

        FlushSection(sections, currentHeading, currentItems);
        return sections;
    }

    internal static string[] SplitLines(string markdown) =>
        markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    private static void FlushSection(List<ChangelogSection> sections, string? heading, List<string> items)
    {
        if (heading is not null && items.Count > 0)
        {
            sections.Add(new ChangelogSection(heading, [.. items]));
        }
    }
}
