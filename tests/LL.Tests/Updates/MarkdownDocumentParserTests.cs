using LL.Core.Updates;
using Xunit;

namespace LL.Tests.Updates;

public sealed class MarkdownDocumentParserTests
{
    [Fact]
    public void Parse_HeadingsBulletsBoldCodeAndLinks_ProducesStructuredSpansWithoutRawTokens()
    {
        const string markdown = """
            ## Changelog
            ### Crashes
            - **RX 9000**: fixed `amdxc64.dll` crash ([issue 348](https://github.com/iceboerg00/larp-amd/issues/348)).
            > Never run `iex` scripts.
            Plain summary line.
            """;

        IReadOnlyList<MarkdownBlock> blocks = MarkdownDocumentParser.Parse(markdown);

        Assert.Equal(5, blocks.Count);
        Assert.Equal(MarkdownBlockKind.Heading2, blocks[0].Kind);
        Assert.Equal("Changelog", blocks[0].Spans[0].Text);

        Assert.Equal(MarkdownBlockKind.Heading3, blocks[1].Kind);
        Assert.Equal("Crashes", blocks[1].Spans[0].Text);

        Assert.Equal(MarkdownBlockKind.Bullet, blocks[2].Kind);
        Assert.Contains(blocks[2].Spans, static s => s.Kind == MarkdownSpanKind.Bold && s.Text == "RX 9000");
        Assert.Contains(blocks[2].Spans, static s => s.Kind == MarkdownSpanKind.Code && s.Text == "amdxc64.dll");
        Assert.Contains(blocks[2].Spans, static s => s.Text.Contains("issue 348", StringComparison.Ordinal));
        Assert.DoesNotContain(blocks[2].Spans, static s => s.Text.Contains("https://", StringComparison.Ordinal));

        Assert.Equal(MarkdownBlockKind.Quote, blocks[3].Kind);
        Assert.Equal(MarkdownBlockKind.Paragraph, blocks[4].Kind);
    }

    [Fact]
    public void ParseBulletItem_EmphasisCodeAndLinks_ProducesCleanSpans()
    {
        MarkdownBlock block = MarkdownDocumentParser.ParseBulletItem(
            "- **RX 9000** fix in `amdxc64.dll`, *ultrawide* and __HDR__ ([#348](https://example.invalid/348))");

        Assert.Equal(MarkdownBlockKind.Bullet, block.Kind);
        Assert.Contains(block.Spans, static s => s.Kind == MarkdownSpanKind.Bold && s.Text == "RX 9000");
        Assert.Contains(block.Spans, static s => s.Kind == MarkdownSpanKind.Code && s.Text == "amdxc64.dll");
        Assert.Contains(block.Spans, static s => s.Kind == MarkdownSpanKind.Italic && s.Text == "ultrawide");
        Assert.Contains(block.Spans, static s => s.Kind == MarkdownSpanKind.Bold && s.Text == "HDR");
        Assert.DoesNotContain(block.Spans, static s => s.Text.Contains('*') || s.Text.Contains('`') || s.Text.Contains("https://", StringComparison.Ordinal));
        Assert.Equal("RX 9000 fix in amdxc64.dll, ultrawide and HDR (#348)", string.Concat(block.Spans.Select(static s => s.Text)));
    }

    [Fact]
    public void ParseBulletItem_SnakeCaseAndCodeWithStars_AreNotTreatedAsEmphasis()
    {
        MarkdownBlock block = MarkdownDocumentParser.ParseBulletItem("set wave_lanes_mode via `LARP_*` vars");

        Assert.Contains(block.Spans, static s => s.Kind == MarkdownSpanKind.Code && s.Text == "LARP_*");
        Assert.DoesNotContain(block.Spans, static s => s.Kind == MarkdownSpanKind.Italic);
        Assert.Contains(block.Spans, static s => s.Kind == MarkdownSpanKind.Plain && s.Text.Contains("wave_lanes_mode", StringComparison.Ordinal));
    }

    [Fact]
    public void Parse_NullOrWhitespace_ReturnsEmpty()
    {
        Assert.Empty(MarkdownDocumentParser.Parse(null));
        Assert.Empty(MarkdownDocumentParser.Parse("   \n---"));
    }
}
