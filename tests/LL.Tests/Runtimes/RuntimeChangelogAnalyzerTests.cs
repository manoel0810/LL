using LL.Core.Runtimes;
using LL.Core.Updates;
using Xunit;

namespace LL.Tests.Runtimes;

/// <summary>Notes are shortened versions of the real larpcity/larp and larp-amd release bodies.</summary>
public sealed class RuntimeChangelogAnalyzerTests
{
    private static readonly RuntimeChangelogRules CityRules = RuntimeTestData.LoadBundled(RuntimeIds.LarpCity).ChangelogRules;

    private const string PostponedFullNote = """

        ## Not in this build
        - **CFG pass:** it changes about 5,300 programs, which is a FULL cache impact, so it waits for a planned rebuild.
        """;

    [Fact]
    public void LarpCity_TldrLineWithProgramCounts_IsPartialAndIgnoresPostponedFullMention()
    {
        string notes = """
            > - **Shader cache impact: one re-translation, then pipelines for 711 of 1,110 programs.** See below.

            ### Shader cache impact
            - **Coming from `v1.3.0`:** every shader is translated again once.
            - The launcher changes touch no shader: cache impact NONE for those.
            """ + PostponedFullNote;

        ChangelogAnalysis analysis = RuntimeChangelogAnalyzer.Analyze(CityRules, notes);

        Assert.Equal(ShaderCacheImpact.Partial, analysis.CacheImpact);
        Assert.True(analysis.RequiresShaderRecompile);
        Assert.Equal("Shader cache impact: one re-translation, then pipelines for 711 of 1,110 programs. See below.", analysis.CacheImpactSummary);
    }

    [Fact]
    public void LarpCity_NoPipelineRebuilt_IsStillPartialBecauseShadersRetranslate()
    {
        ChangelogAnalysis analysis = RuntimeChangelogAnalyzer.Analyze(
            CityRules,
            "> - **Shader cache impact: one re-translation, no pipeline rebuilt.** See below." + PostponedFullNote);

        Assert.Equal(ShaderCacheImpact.Partial, analysis.CacheImpact);
    }

    [Fact]
    public void LarpCity_WithoutTldrLine_ReadsFirstLineOfImpactSection()
    {
        string notes = """
            > - **TL;DR:** the new **scoped shader cache**, the first stable AMD and Linux builds.

            ### Shader cache impact

            - **Coming from `v1.2.x`: FULL, once.** The cache key format changed.
            - Pipelines are rebuilt only for the programs whose output changed (about 51 of 1,110).
            """;

        ChangelogAnalysis analysis = RuntimeChangelogAnalyzer.Analyze(CityRules, notes);

        Assert.Equal(ShaderCacheImpact.Full, analysis.CacheImpact);
        Assert.StartsWith("Coming from v1.2.x: FULL, once.", analysis.CacheImpactSummary, StringComparison.Ordinal);
    }

    [Fact]
    public void LarpCity_ExplicitNoneAndUnstatedImpact()
    {
        Assert.Equal(ShaderCacheImpact.None, RuntimeChangelogAnalyzer.Analyze(CityRules, "> - **Shader cache impact: NONE.**").CacheImpact);

        // A FULL elsewhere in the notes must not be read as this release's impact.
        ChangelogAnalysis unstated = RuntimeChangelogAnalyzer.Analyze(CityRules, "## Fixes\n- Camera fixed." + PostponedFullNote);
        Assert.Equal(ShaderCacheImpact.Unknown, unstated.CacheImpact);
        Assert.Null(unstated.CacheImpactSummary);
        Assert.False(unstated.RequiresShaderRecompile);
    }

    [Theory]
    [InlineData("**Shader recompile: yes**, once.", ShaderCacheImpact.Full)]
    [InlineData("**Shader recompile: no** on Windows: your shaders from 4.6 are kept.", ShaderCacheImpact.None)]
    [InlineData("## Changelog\n- Fixed a crash.", ShaderCacheImpact.Unknown)]
    public void LarpAmd_RecompileYesNo(string notes, ShaderCacheImpact expected)
    {
        ChangelogAnalysis analysis = ChangelogParser.Analyze(notes);
        Assert.Equal(expected, analysis.CacheImpact);
        Assert.Equal(expected == ShaderCacheImpact.Full, analysis.RequiresShaderRecompile);
    }

    [Fact]
    public void RulesWithoutScope_ClassifyTheWholeText_AndSlowPatternsCountAsNoMatch()
    {
        RuntimeChangelogRules loose = new(FullRegex: "rebuild everything", NoneRegex: "nothing changes");
        Assert.Equal(ShaderCacheImpact.Full, RuntimeChangelogAnalyzer.Analyze(loose, "Note: we rebuild everything.").CacheImpact);
        Assert.Equal(ShaderCacheImpact.None, RuntimeChangelogAnalyzer.Analyze(loose, "Shaders: nothing changes.").CacheImpact);

        RuntimeChangelogRules catastrophic = new(FullRegex: "^(a+)+$");
        string input = new string('a', 40) + "!";
        Assert.Equal(ShaderCacheImpact.Unknown, RuntimeChangelogAnalyzer.Analyze(catastrophic, input).CacheImpact);
    }

    [Theory]
    [InlineData("> **Shader-cache notice:** This release includes significant shader translator fixes, so your shader & pipeline cache will rebuild cleanly on first launch.", ShaderCacheImpact.Full)]
    [InlineData("> **100% shader-cache compatible with `v2.1.1` and `v2.1.2`** \u2014 upgrading does not invalidate your shader or pipeline cache.", ShaderCacheImpact.None)]
    public void MiniXS_ReadsItsShaderCacheNotice(string line, ShaderCacheImpact expected)
    {
        RuntimeChangelogRules rules = RuntimeTestData.LoadBundled(RuntimeIds.MiniXS).ChangelogRules;
        string notes = $"## MiniXS\n\n{line}\n\n- Zero-cache CPU speedups and a per-list `byte_views` cache.";

        Assert.Equal(expected, RuntimeChangelogAnalyzer.Analyze(rules, notes).CacheImpact);
    }
}
