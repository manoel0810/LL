using LL.Core.Common;
using LL.Core.Configuration;
using Xunit;

namespace LL.Tests.Configuration;

public sealed class IniParserTests
{
    [Fact]
    public void ParseAndSerialize_WithCommentsAndUnknownKeys_PreservesCommentsAndOrder()
    {
        const string input =
            "; Header comment\n" +
            "stream_budget = default ; keep auto\n" +
            "custom_unknown = #FF0080\n" +
            "\n" +
            "[Graphics]\n" +
            "# Section note\n" +
            "fg_hudless = on\n";

        Result<IniDocument> parsed = IniParser.Parse(input);

        Assert.True(parsed.IsSuccess);
        IniDocument doc = parsed.Value;
        Assert.Equal("default", doc.GetValue("stream_budget"));
        Assert.Equal("#FF0080", doc.GetValue("custom_unknown"));
        Assert.Equal("on", doc.GetValue("fg_hudless", "Graphics"));

        doc.SetValue("stream_budget", "4096");
        doc.SetValue("new_global", "true");
        doc.SetValue("antilag2", "menu", "Graphics");
        doc.SetValue("sensitivity", "1.5", "Controls");

        string output = IniParser.Serialize(doc);
        Assert.Contains("; Header comment", output, StringComparison.Ordinal);
        Assert.Contains("stream_budget = 4096 ; keep auto", output, StringComparison.Ordinal);
        Assert.Contains("custom_unknown = #FF0080", output, StringComparison.Ordinal);
        Assert.Contains("[Controls]\nsensitivity = 1.5", output.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void RemoveKey_ExistingKey_RemovesOnlyTargetedEntry()
    {
        IniDocument doc = IniParser.Parse("a = 1\n[S]\nb = 2\n").Value;

        bool removed = doc.RemoveKey("b", "S");
        bool missing = doc.RemoveKey("missing");

        Assert.True(removed);
        Assert.False(missing);
        Assert.Null(doc.GetValue("b", "S"));
        Assert.Equal("1", doc.GetValue("a"));
        Assert.Single(doc.ToDictionary());
    }

    [Theory]
    [InlineData("[unclosed")]
    [InlineData("line_without_equals")]
    [InlineData("=missing_key")]
    public void Parse_MalformedSyntax_ReturnsFailure(string malformed)
    {
        Result<IniDocument> result = IniParser.Parse(malformed);

        Assert.True(result.IsFailure);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public void Parse_NullContent_ReturnsFailure()
    {
        Result<IniDocument> result = IniParser.Parse(null!);

        Assert.True(result.IsFailure);
        Assert.Equal("ini.null_content", result.Error?.Code);
    }
}
