using LL.Core.Updates;
using Xunit;

namespace LL.Tests.Updates;

public sealed class ChangelogParserTests
{
    [Fact]
    public void Analyze_LarpAmd46Notes_DetectsShaderRecompileWaveLanesResetAndSections()
    {
        const string markdown = """
            **Shader recompile: yes**, once.
            **To update:** If you had set `wave_lanes = 32` as a workaround, set it back to `default`.

            ## Changelog

            ### Crashes
            - **RX 9000: crash while building shaders** fixed.
            - **Device removed** hardened.

            ### Performance
            - **Slow after respawn** fixed.
            """;

        ChangelogAnalysis analysis = ChangelogParser.Analyze(markdown);

        Assert.True(analysis.RequiresShaderRecompile);
        Assert.True(analysis.SuggestsWaveLanesReset);
        Assert.Equal(2, analysis.Sections.Count);
        Assert.Equal("Crashes", analysis.Sections[0].Heading);
        Assert.Equal(2, analysis.Sections[0].Items.Count);
        Assert.Equal("Performance", analysis.Sections[1].Heading);
        Assert.Single(analysis.Sections[1].Items);
    }

    [Fact]
    public void Analyze_EmptyOrNullMarkdown_ReturnsEmptyAnalysis()
    {
        ChangelogAnalysis analysis = ChangelogParser.Analyze("   ");

        Assert.False(analysis.RequiresShaderRecompile);
        Assert.False(analysis.SuggestsWaveLanesReset);
        Assert.Empty(analysis.Sections);
    }

    [Fact]
    public void LarpReleaseInfo_StoresAssetsAndMetadataCorrectly()
    {
        ReleaseAssetInfo asset = new("larp-amd-4.6.zip", 127_010_396, "https://example.invalid/larp.zip", "abc123");
        LarpReleaseInfo release = new(
            "amd-4.6",
            "larp-amd 4.6",
            new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero),
            "Body",
            [asset],
            IsPrerelease: false);

        Assert.Equal("amd-4.6", release.TagName);
        Assert.Equal("larp-amd 4.6", release.Title);
        Assert.Equal("Body", release.BodyMarkdown);
        Assert.False(release.IsPrerelease);
        Assert.Single(release.Assets);
        Assert.Equal("abc123", release.Assets[0].Sha256Digest);
        Assert.Equal(127_010_396, release.Assets[0].SizeBytes);
    }
}
