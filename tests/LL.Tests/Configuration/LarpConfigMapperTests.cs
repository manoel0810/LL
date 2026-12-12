using LL.Core.Common;
using LL.Core.Configuration;
using Xunit;

namespace LL.Tests.Configuration;

public sealed class LarpConfigMapperTests
{
    [Fact]
    public void BuildInvocationPlan_EmptyGamePath_ReturnsFailure()
    {
        Result<LarpInvocationPlan> result = LarpConfigMapper.BuildInvocationPlan(LaunchProfile.Default, "   ");

        Assert.True(result.IsFailure);
        Assert.Equal("config.missing_executable", result.Error?.Code);
    }

    [Fact]
    public void BuildInvocationPlan_SeriesSWithOverrides_MapsCliEnvAndIni()
    {
        LaunchProfile profile = new()
        {
            Console = ConsoleProfile.SeriesS,
            StreamBudgetMb = 3072,
            DisplayMode = DisplayMode.Fullscreen,
            DisplayRefreshHz = 144,
            HdrEnabled = true,
            HdrMaxNits = 1000,
            HdrPaperWhiteNits = 200,
            InputMode = InputControlMode.Mnk,
            Prompts = ButtonPromptStyle.PlayStation,
            MouseSensitivity = 1.75,
            MouseInvertY = true,
            DualSenseLightbar = "7A5CFF",
            WaveWidth = ShaderWaveWidth.Lanes32,
            CompileThreads = ShaderCompileThreads.Fewer,
            FrameGeneration = FrameGenerationMode.Fsr2x,
            FrameGenPacing = FrameGenPacingMode.Larp,
            LowLatency = LowLatencyMode.Off,
            LeaveOutHashes = ["06a8af4c912176a2", "4cc64e0e379e2541"],
            MfgUnlocker = true,
            MfgUnlockerDllPath = @"C:\mods\MFGUnlocker.dll"
        };

        Result<LarpInvocationPlan> result = LarpConfigMapper.BuildInvocationPlan(profile, @"D:\Game\game.exe");

        Assert.True(result.IsSuccess);
        LarpInvocationPlan plan = result.Value;

        Assert.Equal(["run", @"D:\Game\game.exe", "--execute", "--console", "series-s", "--stream-budget", "3072", "--", "-skipToIIS"], plan.Arguments);
        Assert.Equal("mnk", plan.EnvironmentVariables["LARP_CONTROLS"]);
        Assert.Equal("playstation", plan.EnvironmentVariables["LARP_PROMPTS"]);
        Assert.Equal("1.75", plan.EnvironmentVariables["LARP_MOUSE_SENS"]);
        Assert.Equal("1", plan.EnvironmentVariables["LARP_MOUSE_INVERT_Y"]);
        Assert.Equal("7A5CFF", plan.EnvironmentVariables["LARP_DS_LIGHTBAR"]);
        Assert.Equal("fullscreen", plan.EnvironmentVariables["LARP_DISPLAY_MODE"]);
        Assert.False(plan.EnvironmentVariables.ContainsKey("LARP_DISPLAY_REFRESH")); // no runtime reads it
        Assert.Equal("1", plan.EnvironmentVariables["LARP_HDR"]);
        Assert.Equal("1000", plan.EnvironmentVariables["LARP_HDR_MAX_NITS"]);
        Assert.Equal("200", plan.EnvironmentVariables["LARP_HDR_PAPER_WHITE"]);
        Assert.Equal("06a8af4c912176a2,4cc64e0e379e2541", plan.EnvironmentVariables["LARP_LEAVE_OUT"]);
        Assert.Equal("1", plan.EnvironmentVariables["LARP_MFG_UNLOCKER"]);
        Assert.Equal(@"C:\mods\MFGUnlocker.dll", plan.EnvironmentVariables["LARP_MFG_UNLOCKER_DLL"]);

        Assert.Equal("3072", plan.OptionsIniValues["stream_budget"]);
        Assert.Equal("32", plan.OptionsIniValues["wave_lanes"]);
        Assert.Equal("default", plan.OptionsIniValues["compile_threads"]);
        Assert.Equal("off", plan.OptionsIniValues["antilag2"]);
        Assert.Equal("off", plan.OptionsIniValues["xess_fg"]);
        Assert.Equal("off", plan.OptionsIniValues["fg_proxy"]);
    }

    [Fact]
    public void BuildInvocationPlan_DefaultSeriesXAndAlternativeModes_MapsExpectedDefaultsAndSwitches()
    {
        LaunchProfile profile = LaunchProfile.Default with
        {
            Console = ConsoleProfile.SeriesX,
            DisplayMode = DisplayMode.Windowed,
            InputMode = InputControlMode.Pad,
            Prompts = ButtonPromptStyle.Xbox,
            LowLatency = LowLatencyMode.On,
            FgHudless = false,
            NoLiveQuads = true,
            PipelineHold = true,
            NoMods = true,
            AmdGlassPrepass = true,
            DarkTitle = "0",
            DualSenseLightbar = " "
        };

        Result<LarpInvocationPlan> result = LarpConfigMapper.BuildInvocationPlan(profile, @"D:\Game\game.exe");

        Assert.True(result.IsSuccess);
        LarpInvocationPlan plan = result.Value;

        Assert.Equal(["run", @"D:\Game\game.exe", "--execute", "--", "-skipToIIS"], plan.Arguments);
        Assert.Equal("pad", plan.EnvironmentVariables["LARP_CONTROLS"]);
        Assert.Equal("xbox", plan.EnvironmentVariables["LARP_PROMPTS"]);
        Assert.Equal("windowed", plan.EnvironmentVariables["LARP_DISPLAY_MODE"]);
        Assert.Equal("0", plan.EnvironmentVariables["LARP_DARK_TITLE"]);
        Assert.False(plan.EnvironmentVariables.ContainsKey("LARP_DS_LIGHTBAR")); // blank: the game's own light
        Assert.Equal("1", plan.EnvironmentVariables["LARP_NO_MODS"]);
        Assert.Equal("1", plan.EnvironmentVariables["LARP_AMD_GLASS_PREPASS"]);
        Assert.Equal("default", plan.OptionsIniValues["stream_budget"]);
        Assert.Equal("off", plan.OptionsIniValues["fg_hudless"]);
        Assert.Equal("on", plan.OptionsIniValues["antilag2"]);
        Assert.Equal("all", plan.OptionsIniValues["no_live_quads"]);
        Assert.Equal("drawn", plan.OptionsIniValues["pipeline_hold"]);
        Assert.Equal("2", plan.OptionsIniValues["xess_fg"]);
        Assert.Equal("on", plan.OptionsIniValues["fg_proxy"]);

        LaunchProfile keysProfile = LaunchProfile.Default with { Prompts = ButtonPromptStyle.Keys };
        LarpInvocationPlan keysPlan = LarpConfigMapper.BuildInvocationPlan(keysProfile, @"D:\Game\game.exe").Value;
        Assert.Equal("keys", keysPlan.EnvironmentVariables["LARP_PROMPTS"]);
    }

    [Fact]
    public void ApplyIniOverrides_RealOptionsIni_HydratesProfileSettings()
    {
        const string iniText = """
            stream_budget = 4096
            wave_lanes = 32
            compile_threads = max
            fg_hudless = off
            antilag2 = on
            fg_proxy = off
            xess_fg = off
            amd_leave_out = default,4cc64e0e379e2541
            leave_out = 3e28ebd6128bd351
            no_live_quads = all
            pipeline_hold = drawn
            """;

        IniDocument doc = IniParser.Parse(iniText).Value;
        LaunchProfile hydrated = LarpConfigMapper.ApplyIniOverrides(LaunchProfile.Default, doc);

        Assert.Equal(4096, hydrated.StreamBudgetMb);
        Assert.Equal(ShaderWaveWidth.Lanes32, hydrated.WaveWidth);
        Assert.Equal(ShaderCompileThreads.Max, hydrated.CompileThreads);
        Assert.False(hydrated.FgHudless);
        Assert.Equal(LowLatencyMode.On, hydrated.LowLatency);
        Assert.Equal(FrameGenPacingMode.Larp, hydrated.FrameGenPacing);
        Assert.Equal(FrameGenerationMode.Fsr2x, hydrated.FrameGeneration);
        Assert.Equal("default,4cc64e0e379e2541", hydrated.AmdLeaveOut);
        Assert.Equal(["3e28ebd6128bd351"], hydrated.LeaveOutHashes);
        Assert.True(hydrated.NoLiveQuads);
        Assert.True(hydrated.PipelineHold);
    }

    [Fact]
    public void BuildInvocationPlan_GameFolderInsteadOfExe_TargetsTitleExecutable()
    {
        string folder = Path.Combine("A:", "GTA6.Xbox.v1.0.2.1");

        LarpInvocationPlan plan = LarpConfigMapper.BuildInvocationPlan(LaunchProfile.Default, folder + Path.DirectorySeparatorChar).Value;

        Assert.Equal(Path.Combine(folder, LarpConfigMapper.TitleExecutableName), plan.Arguments[1]);
    }

    [Theory]
    [InlineData(@"D:\Game\game_scarlett_master.exe")]
    [InlineData(@"D:\Game\GAME_SCARLETT_MASTER.EXE")]
    public void ResolveTitleExecutable_ExePath_IsKeptAsIs(string exePath)
    {
        Assert.Equal(exePath, LarpConfigMapper.ResolveTitleExecutable($"  \"{exePath}\" "));
    }

    [Fact]
    public void BuildInvocationPlan_DefaultAmdLeaveOut_IsNotExportedAsEnvironment()
    {
        LarpInvocationPlan plan = LarpConfigMapper.BuildInvocationPlan(LaunchProfile.Default, @"D:\Game\game.exe").Value;

        Assert.False(plan.EnvironmentVariables.ContainsKey("LARP_AMD_LEAVE_OUT"));
        Assert.Equal("default", plan.OptionsIniValues["amd_leave_out"]);
        Assert.Equal("max", plan.OptionsIniValues["compile_threads"]);
    }

    [Fact]
    public void FormatCommandLine_PathsWithSpaces_AreQuoted()
    {
        string line = LarpConfigMapper.FormatCommandLine(
            @"C:\Users\me\larp amd\bin\larp.exe",
            ["run", @"A:\My Games\game_scarlett_master.exe", "--execute", "--", "-skipToIIS"]);

        Assert.Equal(
            """
            "C:\Users\me\larp amd\bin\larp.exe" run "A:\My Games\game_scarlett_master.exe" --execute -- -skipToIIS
            """,
            line);
    }
}
