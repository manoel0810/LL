namespace LL.Core.Configuration;

public enum ConsoleProfile
{
    SeriesX = 0,
    SeriesS = 1
}

public enum DisplayMode
{
    Windowed = 0,
    Borderless = 1,
    Fullscreen = 2
}

public enum UpscalerMode
{
    Off = 0,
    Fsr = 1,
    Xess = 2,
    Dlss = 3
}

public enum FrameGenerationMode
{
    Off = 0,
    Xess2x = 1,
    Fsr2x = 2,
    DlssG = 3,
    NativeMfg = 4
}

public enum FrameGenPacingMode
{
    Auto = 0,
    SwapChain = 1,
    Larp = 2
}

public enum LowLatencyMode
{
    Off = 0,
    Menu = 1,
    On = 2
}

public enum InputControlMode
{
    Auto = 0,
    Mnk = 1,
    Pad = 2
}

public enum ButtonPromptStyle
{
    Auto = 0,
    Xbox = 1,
    PlayStation = 2,
    Keys = 3
}

public enum ShaderWaveWidth
{
    Default = 0,
    Lanes32 = 1
}

public enum ShaderCompileThreads
{
    Max = 0,
    Fewer = 1
}

/// <summary>
/// Typed configuration representing all launcher-managed options, environment variables, and INI overrides.
/// </summary>
public sealed record LaunchProfile
{
    public ConsoleProfile Console { get; init; } = ConsoleProfile.SeriesX;

    public int? StreamBudgetMb { get; init; }

    public DisplayMode DisplayMode { get; init; } = DisplayMode.Borderless;

    public int? DisplayRefreshHz { get; init; }

    public string DarkTitle { get; init; } = "auto";

    public double Exposure { get; init; }

    public bool HdrEnabled { get; init; }

    public int? HdrMaxNits { get; init; }

    public int HdrPaperWhiteNits { get; init; } = 150;

    public int? FrameRateCap { get; init; }

    public UpscalerMode Upscaler { get; init; } = UpscalerMode.Fsr;

    public FrameGenerationMode FrameGeneration { get; init; } = FrameGenerationMode.Xess2x;

    public FrameGenPacingMode FrameGenPacing { get; init; } = FrameGenPacingMode.Auto;

    public bool FgHudless { get; init; } = true;

    public LowLatencyMode LowLatency { get; init; } = LowLatencyMode.Menu;

    public InputControlMode InputMode { get; init; } = InputControlMode.Auto;

    public ButtonPromptStyle Prompts { get; init; } = ButtonPromptStyle.Auto;

    public double MouseSensitivity { get; init; } = 1.0;

    public bool MouseInvertY { get; init; }

    public bool WheelScrollInvert { get; init; }

    public bool VehicleAutoCenter { get; init; } = true;

    public bool DualSenseTriggers { get; init; } = true;

    public bool DualSenseTriggerRumble { get; init; }

    public string DualSenseLightbar { get; init; } = "off";

    public ShaderWaveWidth WaveWidth { get; init; } = ShaderWaveWidth.Default;

    public ShaderCompileThreads CompileThreads { get; init; } = ShaderCompileThreads.Max;

    public string AmdLeaveOut { get; init; } = "default";

    public IReadOnlyList<string> LeaveOutHashes { get; init; } = [];

    public bool AmdGlassPrepass { get; init; }

    public bool NoLiveQuads { get; init; }

    public bool PipelineHold { get; init; }

    public bool NoMods { get; init; }

    public bool MfgUnlocker { get; init; }

    public string? MfgUnlockerDllPath { get; init; }

    public static LaunchProfile Default => new();
}

/// <summary>
/// Concrete CLI arguments, <c>LARP_*</c> environment variables, and <c>options.ini</c> entries produced by <see cref="LarpConfigMapper"/>.
/// </summary>
public sealed record LarpInvocationPlan(
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> EnvironmentVariables,
    IReadOnlyDictionary<string, string> OptionsIniValues);
