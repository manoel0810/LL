using System.Text.RegularExpressions;

namespace LL.Core.Updates;

public enum MarkdownBlockKind
{
    Paragraph = 0,
    Heading1 = 1,
    Heading2 = 2,
    Heading3 = 3,
    Bullet = 4,
    Quote = 5
}

public enum MarkdownSpanKind
{
    Plain = 0,
    Bold = 1,
    Code = 2,
    Italic = 3
}

public sealed record MarkdownSpan(MarkdownSpanKind Kind, string Text);

public sealed record MarkdownBlock(MarkdownBlockKind Kind, IReadOnlyList<MarkdownSpan> Spans);

/// <summary>
/// Lightweight, zero-dependency Markdown block and inline parser for rendering GitHub Release changelogs cleanly.
/// </summary>
public static partial class MarkdownDocumentParser
{
    public static IReadOnlyList<MarkdownBlock> Parse(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return [];
        }

        List<MarkdownBlock> blocks = [];
        string[] lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        foreach (string raw in lines)
        {
            string trimmed = raw.Trim();
            if (trimmed.Length == 0 || trimmed == "---")
            {
                continue;
            }

            if (trimmed.StartsWith("### ", StringComparison.Ordinal))
            {
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Heading3, ParseSpans(trimmed[4..].Trim())));
            }
            else if (trimmed.StartsWith("## ", StringComparison.Ordinal))
            {
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Heading2, ParseSpans(trimmed[3..].Trim())));
            }
            else if (trimmed.StartsWith("# ", StringComparison.Ordinal))
            {
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Heading1, ParseSpans(trimmed[2..].Trim())));
            }
            else if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Bullet, ParseSpans(trimmed[2..].Trim())));
            }
            else if (trimmed.StartsWith("> ", StringComparison.Ordinal))
            {
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Quote, ParseSpans(trimmed[2..].Trim())));
            }
            else
            {
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Paragraph, ParseSpans(trimmed)));
            }
        }

        return blocks;
    }

    /// <summary>
    /// Parses a single Markdown line (e.g. a changelog bullet item) into inline spans, stripping list markers.
    /// </summary>
    public static MarkdownBlock ParseBulletItem(string? item)
    {
        string trimmed = (item ?? string.Empty).Trim();
        if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
        {
            trimmed = trimmed[2..].Trim();
        }

        return new MarkdownBlock(MarkdownBlockKind.Bullet, ParseSpans(trimmed));
    }

    internal static IReadOnlyList<MarkdownSpan> ParseSpans(string line)
    {
        // Strip markdown link syntax [label](url) -> label for clean native text rendering.
        string cleaned = MarkdownLinkRegex().Replace(line, "${label}");
        List<MarkdownSpan> spans = [];
        int cursor = 0;

        foreach (Match match in InlineTokenRegex().Matches(cleaned))
        {
            if (match.Index > cursor)
            {
                spans.Add(new MarkdownSpan(MarkdownSpanKind.Plain, cleaned[cursor..match.Index]));
            }

            if (match.Groups["bold"].Success)
            {
                spans.Add(new MarkdownSpan(MarkdownSpanKind.Bold, match.Groups["bold"].Value));
            }
            else if (match.Groups["bold2"].Success)
            {
                spans.Add(new MarkdownSpan(MarkdownSpanKind.Bold, match.Groups["bold2"].Value));
            }
            else if (match.Groups["italic"].Success)
            {
                spans.Add(new MarkdownSpan(MarkdownSpanKind.Italic, match.Groups["italic"].Value));
            }
            else if (match.Groups["italic2"].Success)
            {
                spans.Add(new MarkdownSpan(MarkdownSpanKind.Italic, match.Groups["italic2"].Value));
            }
            else if (match.Groups["code"].Success)
            {
                spans.Add(new MarkdownSpan(MarkdownSpanKind.Code, match.Groups["code"].Value));
            }

            cursor = match.Index + match.Length;
        }

        if (cursor < cleaned.Length)
        {
            spans.Add(new MarkdownSpan(MarkdownSpanKind.Plain, cleaned[cursor..]));
        }

        if (spans.Count == 0 && cleaned.Length > 0)
        {
            spans.Add(new MarkdownSpan(MarkdownSpanKind.Plain, cleaned));
        }

        return spans;
    }

    [GeneratedRegex(@"\[(?<label>[^\]]+)\]\([^\)]+\)", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownLinkRegex();

    // Order matters: code spans win over emphasis, and bold (**) is matched before single-star italics.
    [GeneratedRegex(@"`(?<code>[^`]+)`|\*\*(?<bold>.+?)\*\*|(?<![\w_])__(?<bold2>.+?)__(?![\w_])|(?<![\w*])\*(?<italic>[^*\s](?:[^*]*?[^*\s])?)\*(?![\w*])|(?<![\w_])_(?<italic2>[^_\s](?:[^_]*?[^_\s])?)_(?![\w_])", RegexOptions.CultureInvariant)]
    private static partial Regex InlineTokenRegex();
}
