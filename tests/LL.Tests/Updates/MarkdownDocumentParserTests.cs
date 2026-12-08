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
    public void Parse_NullOrWhitespace_ReturnsEmpty()
    {
        Assert.Empty(MarkdownDocumentParser.Parse(null));
        Assert.Empty(MarkdownDocumentParser.Parse("   \n---"));
    }
}
