using System.Text.RegularExpressions;

namespace LL.Core.Updates;

/// <summary>
/// Parses GitHub Release markdown notes from <c>iceboerg00/larp-amd</c> into structured sections and upgrade alerts.
/// </summary>
public static partial class ChangelogParser
{
    public static ChangelogAnalysis Analyze(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return new ChangelogAnalysis(false, false, []);
        }

        bool requiresShaderRecompile = ShaderRecompileRegex().IsMatch(markdown);
        bool suggestsWaveLanesReset = WaveLanesResetRegex().IsMatch(markdown);

        List<ChangelogSection> sections = [];
        string? currentHeading = null;
        List<string> currentItems = [];

        string[] lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        foreach (string rawLine in lines)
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

        return new ChangelogAnalysis(requiresShaderRecompile, suggestsWaveLanesReset, sections);
    }

    private static void FlushSection(List<ChangelogSection> sections, string? heading, List<string> items)
    {
        if (heading is not null && items.Count > 0)
        {
            sections.Add(new ChangelogSection(heading, [.. items]));
        }
    }

    [GeneratedRegex(@"shader\s+recompile\*{0,2}\s*:\s*\*{0,2}\s*yes", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ShaderRecompileRegex();

    [GeneratedRegex(@"wave_lanes\s*=\s*32.*?back\s+to\s+[`""']?(default|auto)[`""']?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WaveLanesResetRegex();
}
