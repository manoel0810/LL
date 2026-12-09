using LL.Core.Updates;

namespace LL.Core.Runtimes;

/// <summary>
/// Classifies a release's shader cache impact (<c>NONE</c> / <c>PARTIAL</c> / <c>FULL</c>) from its notes using a
/// runtime's <see cref="RuntimeChangelogRules"/>.
/// </summary>
/// <remarks>
/// Release notes mention "FULL" or "NONE" in unrelated places too (e.g. a postponed change "which is a FULL cache
/// impact"), so the patterns are tested only on the scope that states this release's impact: the line matching
/// <see cref="RuntimeChangelogRules.ImpactScopeRegex"/>, else the first line under the heading matching
/// <see cref="RuntimeChangelogRules.ImpactSectionHeadingRegex"/>, else (no scope rule) the whole text.
/// </remarks>
public static class RuntimeChangelogAnalyzer
{
    private const int MaxSummaryLength = 220;

    public static ChangelogAnalysis Analyze(RuntimeChangelogRules rules, string? markdown)
    {
        ArgumentNullException.ThrowIfNull(rules);

        if (string.IsNullOrWhiteSpace(markdown))
        {
            return new ChangelogAnalysis(ShaderCacheImpact.Unknown, false, []);
        }

        string[] lines = ChangelogParser.SplitLines(markdown);
        string? scopeLine = FindScopeLine(rules, lines);
        bool hasScopeRules = rules.ImpactScopeRegex is not null || rules.ImpactSectionHeadingRegex is not null;
        string? scope = scopeLine ?? (hasScopeRules ? null : markdown);

        ShaderCacheImpact impact = scope is null ? ShaderCacheImpact.Unknown : Classify(rules, scope);
        string? summary = scopeLine is not null && impact != ShaderCacheImpact.Unknown ? Summarize(scopeLine) : null;
        bool waveLanes = RuntimePatterns.IsMatch(rules.WaveLanesResetRegex, markdown);

        return new ChangelogAnalysis(impact, waveLanes, ChangelogParser.ParseSections(markdown), summary);
    }

    private static string? FindScopeLine(RuntimeChangelogRules rules, string[] lines)
    {
        if (rules.ImpactScopeRegex is { } scopeRegex
            && lines.FirstOrDefault(line => RuntimePatterns.IsMatch(scopeRegex, line)) is { } scoped)
        {
            return scoped;
        }

        if (rules.ImpactSectionHeadingRegex is not { } headingRegex)
        {
            return null;
        }

        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            if (!trimmed.StartsWith('#') || !RuntimePatterns.IsMatch(headingRegex, trimmed))
            {
                continue;
            }

            for (int j = i + 1; j < lines.Length; j++)
            {
                string candidate = lines[j].Trim();
                if (candidate.StartsWith('#'))
                {
                    return null;
                }

                if (candidate.Length > 0)
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static ShaderCacheImpact Classify(RuntimeChangelogRules rules, string scope)
    {
        if (RuntimePatterns.IsMatch(rules.FullRegex, scope))
        {
            return ShaderCacheImpact.Full;
        }

        if (RuntimePatterns.IsMatch(rules.PartialRegex, scope))
        {
            return ShaderCacheImpact.Partial;
        }

        return RuntimePatterns.IsMatch(rules.NoneRegex, scope) ? ShaderCacheImpact.None : ShaderCacheImpact.Unknown;
    }

    /// <summary>The scope line without list/quote markers and emphasis, shortened for a banner.</summary>
    private static string Summarize(string line)
    {
        string text = line.Trim().TrimStart('>', ' ', '-', '*', '+').Trim();
        text = text.Replace("**", string.Empty, StringComparison.Ordinal).Replace("`", string.Empty, StringComparison.Ordinal);
        return text.Length <= MaxSummaryLength ? text : string.Concat(text.AsSpan(0, MaxSummaryLength - 1), "…");
    }
}
