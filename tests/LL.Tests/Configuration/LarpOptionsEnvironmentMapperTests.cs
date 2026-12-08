using LL.Core.Configuration;
using Xunit;

namespace LL.Tests.Configuration;

public sealed class LarpOptionsEnvironmentMapperTests
{
    private static readonly string BinDir = Path.Combine("C:", "larp", "bin");

    private static IniDocument ParseIni(string content) => IniParser.Parse(content).Value;

    [Fact]
    public void Build_UpstreamDefaultOptionsIni_SetsOnlyWhatLaunchPs1Sets()
    {
        // The options.ini shipped with larp-amd 4.6 (all defaults).
        IniDocument ini = ParseIni("""
            ; What series-x.cmd and series-s.cmd start the game with: read at each launch.
            frame_rate = default
            stream_budget = default
            wave_lanes = default
            gpu_debug = on
            compile_threads = max
            leave_out = none
            fg_hudless = on
            amd_leave_out = default
            pipeline_hold = all
            fg_proxy = on
            antilag2 = menu
            xess_fg = 2
            game_taa = keep
            prompts = auto
            """);

        LarpOptionsEnvironment result = LarpOptionsEnvironmentMapper.Build(ini, BinDir, xessAvailable: false);

        Assert.Equal(
            new Dictionary<string, string>
            {
                ["LARP_DLSS_PATH"] = Path.Combine(BinDir, "dlss"),
                ["LARP_FSR_PATH"] = Path.Combine(BinDir, "fsr"),
                ["LARP_D3D12_DRED"] = "1",
                ["LARP_PRELOAD_THREADS"] = "max",
                ["LARP_FSR_FG_PROXY"] = "1",
                ["LARP_KEEP_GAME_TAA"] = "1"
            },
            result.Variables);
        Assert.Null(result.EmptyShaderReplaceDirectory);
    }

    [Fact]
    public void Build_NonDefaultOptions_MapToUpstreamVariables()
    {
        IniDocument ini = ParseIni("""
            frame_rate = 60
            wave_lanes = 32
            darner_mouse = on
            gpu_debug = off
            compile_threads = default
            leave_out = 3e28ebd6128bd351
            fg_hudless = off
            no_live_quads = off
            amd_leave_out = default,4cc64e0e379e2541
            pipeline_hold = drawn
            fg_proxy = off
            antilag2 = off
            xess_fg = 3
            game_taa = auto
            prompts = playstation
            heap_first_lane = on
            audio_reverb = off
            shader_replace = off
            """);

        LarpOptionsEnvironment result = LarpOptionsEnvironmentMapper.Build(ini, BinDir, xessAvailable: true);
        IReadOnlyDictionary<string, string> env = result.Variables;

        Assert.Equal("60", env["LARP_FRAME_RATE"]);
        Assert.Equal("32", env["LARP_HOST_MAX_WAVE"]);
        Assert.Equal("1", env["LARP_MNK"]);
        Assert.False(env.ContainsKey("LARP_D3D12_DRED"));
        Assert.False(env.ContainsKey("LARP_PRELOAD_THREADS"));
        Assert.Equal("3e28ebd6128bd351", env["LARP_LEAVE_OUT"]);
        Assert.Equal("0", env["LARP_FG_HUDLESS"]);
        Assert.Equal("0", env["LARP_NO_LIVE_QUADS"]);
        Assert.Equal("default,4cc64e0e379e2541", env["LARP_AMD_LEAVE_OUT"]);
        Assert.Equal("drawn", env["LARP_PIPELINE_HOLD"]);
        Assert.False(env.ContainsKey("LARP_FSR_FG_PROXY"));
        Assert.Equal("0", env["LARP_ANTILAG2"]);
        Assert.Equal("3", env["LARP_XESS_FG"]);
        Assert.Equal(Path.Combine(BinDir, "xess"), env["LARP_XESS_PATH"]);
        Assert.False(env.ContainsKey("LARP_KEEP_GAME_TAA"));
        Assert.Equal("playstation", env["LARP_PROMPTS"]);
        Assert.Equal("1", env["LARP_HEAP_FIRST_LANE"]);
        Assert.Equal("0", env["LARP_DSP_CONVOLVE"]);
        Assert.Equal(Path.Combine(BinDir, "shader-replace-none"), env["LARP_SHADER_REPLACE"]);
        Assert.Equal(env["LARP_SHADER_REPLACE"], result.EmptyShaderReplaceDirectory);
    }

    [Fact]
    public void Build_XessRequestedButSdkMissing_FallsBackToInGameFrameGeneration()
    {
        LarpOptionsEnvironment result = LarpOptionsEnvironmentMapper.Build(ParseIni("xess_fg = 2"), BinDir, xessAvailable: false);

        Assert.False(result.Variables.ContainsKey("LARP_XESS_FG"));
        Assert.False(result.Variables.ContainsKey("LARP_XESS_PATH"));
    }

    [Fact]
    public void Build_NoOptionsIni_UsesUpstreamDefaults()
    {
        LarpOptionsEnvironment result = LarpOptionsEnvironmentMapper.Build(null, BinDir, xessAvailable: false);

        Assert.Equal("1", result.Variables["LARP_D3D12_DRED"]);
        Assert.Equal("max", result.Variables["LARP_PRELOAD_THREADS"]);
    }
}
