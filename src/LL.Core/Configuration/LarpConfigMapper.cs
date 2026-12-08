using System.Globalization;
using LL.Core.Common;

namespace LL.Core.Configuration;

/// <summary>
/// Maps a typed <see cref="LaunchProfile"/> into exact <c>larp.exe</c> CLI flags, <c>LARP_*</c> environment variables, and <c>options.ini</c> entries.
/// </summary>
public static class LarpConfigMapper
{
    public static Result<LarpInvocationPlan> BuildInvocationPlan(LaunchProfile profile, string gameExecutablePath)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (string.IsNullOrWhiteSpace(gameExecutablePath))
        {
            return Result<LarpInvocationPlan>.Failure(
                "config.missing_executable",
                "Game executable path cannot be empty.");
        }

        List<string> args =
        [
            "run",
            gameExecutablePath,
            "--execute",
            "--console",
            profile.Console == ConsoleProfile.SeriesX ? "series-x" : "series-s"
        ];

        if (profile.StreamBudgetMb is > 0)
        {
            args.Add("--stream-budget");
            args.Add(profile.StreamBudgetMb.Value.ToString(CultureInfo.InvariantCulture));
        }

        Dictionary<string, string> env = new(StringComparer.Ordinal)
        {
            ["LARP_CONTROLS"] = profile.InputMode switch
            {
                InputControlMode.Mnk => "mnk",
                InputControlMode.Pad => "pad",
                _ => "auto"
            },
            ["LARP_PROMPTS"] = profile.Prompts switch
            {
                ButtonPromptStyle.Xbox => "xbox",
                ButtonPromptStyle.PlayStation => "playstation",
                ButtonPromptStyle.Keys => "keys",
                _ => "auto"
            },
            ["LARP_MOUSE_SENS"] = Math.Clamp(profile.MouseSensitivity, 0.1, 10.0).ToString("0.##", CultureInfo.InvariantCulture),
            ["LARP_MOUSE_INVERT_Y"] = ToFlag(profile.MouseInvertY),
            ["LARP_WHEEL_SCROLL_INVERT"] = ToFlag(profile.WheelScrollInvert),
            ["LARP_VEHICLE_AUTO_CENTER"] = ToFlag(profile.VehicleAutoCenter),
            ["LARP_DS_TRIGGERS"] = ToFlag(profile.DualSenseTriggers),
            ["LARP_DS_TRIGGER_RUMBLE"] = ToFlag(profile.DualSenseTriggerRumble),
            ["LARP_DS_LIGHTBAR"] = string.IsNullOrWhiteSpace(profile.DualSenseLightbar) ? "off" : profile.DualSenseLightbar.Trim(),
            ["LARP_DISPLAY_MODE"] = profile.DisplayMode switch
            {
                DisplayMode.Windowed => "windowed",
                DisplayMode.Fullscreen => "fullscreen",
                _ => "borderless"
            },
            ["LARP_DARK_TITLE"] = string.IsNullOrWhiteSpace(profile.DarkTitle) ? "auto" : profile.DarkTitle.Trim(),
            ["LARP_EXPOSURE"] = Math.Clamp(profile.Exposure, -2.0, 2.0).ToString("0.##", CultureInfo.InvariantCulture),
            ["LARP_HDR"] = ToFlag(profile.HdrEnabled),
            ["LARP_HDR_PAPER_WHITE"] = Math.Clamp(profile.HdrPaperWhiteNits, 80, 500).ToString(CultureInfo.InvariantCulture),
            ["LARP_NO_MODS"] = ToFlag(profile.NoMods),
            ["LARP_AMD_GLASS_PREPASS"] = ToFlag(profile.AmdGlassPrepass),
            ["LARP_AMD_LEAVE_OUT"] = string.IsNullOrWhiteSpace(profile.AmdLeaveOut) ? "default" : profile.AmdLeaveOut.Trim(),
            ["LARP_MFG_UNLOCKER"] = ToFlag(profile.MfgUnlocker)
        };

        if (profile.DisplayMode == DisplayMode.Fullscreen && profile.DisplayRefreshHz is >= 24 and <= 500)
        {
            env["LARP_DISPLAY_REFRESH"] = profile.DisplayRefreshHz.Value.ToString(CultureInfo.InvariantCulture);
        }

        if (profile.HdrEnabled && profile.HdrMaxNits is >= 200 and <= 10000)
        {
            env["LARP_HDR_MAX_NITS"] = profile.HdrMaxNits.Value.ToString(CultureInfo.InvariantCulture);
        }

        if (profile.LeaveOutHashes.Count > 0)
        {
            env["LARP_LEAVE_OUT"] = string.Join(',', profile.LeaveOutHashes.Where(static h => !string.IsNullOrWhiteSpace(h)).Select(static h => h.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(profile.MfgUnlockerDllPath))
        {
            env["LARP_MFG_UNLOCKER_DLL"] = profile.MfgUnlockerDllPath.Trim();
        }

        Dictionary<string, string> ini = new(StringComparer.OrdinalIgnoreCase)
        {
            ["stream_budget"] = profile.StreamBudgetMb is > 0
                ? profile.StreamBudgetMb.Value.ToString(CultureInfo.InvariantCulture)
                : "default",
            ["wave_lanes"] = profile.WaveWidth == ShaderWaveWidth.Lanes32 ? "32" : "default",
            ["compile_threads"] = profile.CompileThreads == ShaderCompileThreads.Fewer ? "fewer" : "max",
            ["fg_hudless"] = profile.FgHudless ? "on" : "off",
            ["antilag2"] = profile.LowLatency switch
            {
                LowLatencyMode.Off => "off",
                LowLatencyMode.On => "on",
                _ => "menu"
            },
            ["amd_leave_out"] = env["LARP_AMD_LEAVE_OUT"],
            ["no_live_quads"] = profile.NoLiveQuads ? "all" : "default",
            ["pipeline_hold"] = profile.PipelineHold ? "drawn" : "all",
            ["xess_fg"] = profile.FrameGeneration == FrameGenerationMode.Xess2x ? "2" : "off",
            ["fg_proxy"] = profile.FrameGenPacing == FrameGenPacingMode.Larp ? "off" : "on"
        };

        return Result<LarpInvocationPlan>.Success(new LarpInvocationPlan(args, env, ini));
    }

    /// <summary>
    /// Hydrates a <see cref="LaunchProfile"/> from an existing <c>options.ini</c> file
    /// (such as a pre-configured local <c>larp-amd</c> installation).
    /// </summary>
    public static LaunchProfile ApplyIniOverrides(LaunchProfile baseline, IniDocument ini)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(ini);

        int? streamBudget = baseline.StreamBudgetMb;
        if (ini.GetValue("stream_budget") is { } budgetRaw)
        {
            streamBudget = string.Equals(budgetRaw, "default", StringComparison.OrdinalIgnoreCase)
                ? null
                : int.TryParse(budgetRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedMb) && parsedMb > 0
                    ? parsedMb
                    : baseline.StreamBudgetMb;
        }

        ShaderWaveWidth waveWidth = ini.GetValue("wave_lanes") switch
        {
            { } w when string.Equals(w, "32", StringComparison.OrdinalIgnoreCase) => ShaderWaveWidth.Lanes32,
            { } w when string.Equals(w, "default", StringComparison.OrdinalIgnoreCase) => ShaderWaveWidth.Default,
            _ => baseline.WaveWidth
        };

        ShaderCompileThreads compileThreads = ini.GetValue("compile_threads") switch
        {
            { } c when string.Equals(c, "max", StringComparison.OrdinalIgnoreCase) => ShaderCompileThreads.Max,
            { } c when !string.IsNullOrWhiteSpace(c) => ShaderCompileThreads.Fewer,
            _ => baseline.CompileThreads
        };

        bool fgHudless = ini.GetValue("fg_hudless") switch
        {
            { } f when string.Equals(f, "off", StringComparison.OrdinalIgnoreCase) => false,
            { } f when string.Equals(f, "on", StringComparison.OrdinalIgnoreCase) => true,
            _ => baseline.FgHudless
        };

        LowLatencyMode lowLatency = ini.GetValue("antilag2") switch
        {
            { } a when string.Equals(a, "off", StringComparison.OrdinalIgnoreCase) => LowLatencyMode.Off,
            { } a when string.Equals(a, "on", StringComparison.OrdinalIgnoreCase) => LowLatencyMode.On,
            { } a when string.Equals(a, "menu", StringComparison.OrdinalIgnoreCase) => LowLatencyMode.Menu,
            _ => baseline.LowLatency
        };

        FrameGenPacingMode pacing = ini.GetValue("fg_proxy") switch
        {
            { } p when string.Equals(p, "off", StringComparison.OrdinalIgnoreCase) => FrameGenPacingMode.Larp,
            { } p when string.Equals(p, "on", StringComparison.OrdinalIgnoreCase) => FrameGenPacingMode.SwapChain,
            _ => baseline.FrameGenPacing
        };

        FrameGenerationMode frameGen = ini.GetValue("xess_fg") switch
        {
            { } x when x is "2" or "3" or "4" || string.Equals(x, "on", StringComparison.OrdinalIgnoreCase)
                => FrameGenerationMode.Xess2x,
            { } x when string.Equals(x, "off", StringComparison.OrdinalIgnoreCase) && baseline.FrameGeneration == FrameGenerationMode.Xess2x
                => FrameGenerationMode.Fsr2x,
            _ => baseline.FrameGeneration
        };

        string amdLeaveOut = ini.GetValue("amd_leave_out") is { } alo && !string.IsNullOrWhiteSpace(alo)
            ? alo.Trim()
            : baseline.AmdLeaveOut;

        IReadOnlyList<string> leaveOutHashes = ini.GetValue("leave_out") is { } lo &&
            !string.Equals(lo, "none", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(lo)
            ? lo.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : baseline.LeaveOutHashes;

        bool noLiveQuads = ini.GetValue("no_live_quads") is { } nlq
            ? string.Equals(nlq, "all", StringComparison.OrdinalIgnoreCase) || string.Equals(nlq, "on", StringComparison.OrdinalIgnoreCase)
            : baseline.NoLiveQuads;

        bool pipelineHold = ini.GetValue("pipeline_hold") is { } ph
            ? string.Equals(ph, "drawn", StringComparison.OrdinalIgnoreCase) || string.Equals(ph, "on", StringComparison.OrdinalIgnoreCase)
            : baseline.PipelineHold;

        return baseline with
        {
            StreamBudgetMb = streamBudget,
            WaveWidth = waveWidth,
            CompileThreads = compileThreads,
            FgHudless = fgHudless,
            LowLatency = lowLatency,
            FrameGenPacing = pacing,
            FrameGeneration = frameGen,
            AmdLeaveOut = amdLeaveOut,
            LeaveOutHashes = leaveOutHashes,
            NoLiveQuads = noLiveQuads,
            PipelineHold = pipelineHold
        };
    }

    private static string ToFlag(bool value) => value ? "1" : "0";
}
