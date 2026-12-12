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
    Dlss = 3,

    /// <summary>LarpCity's DittoSR upscaler (<c>LARP_UPSCALER=dittosr</c>); runtimes without it ignore the choice.</summary>
    DittoSr = 4,

    /// <summary>Leave the choice to the runtime (LarpCity: DLSS where ready, else FSR).</summary>
    Auto = 5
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

/// <summary>NVIDIA Reflex mode for runtimes that expose it (<c>LARP_REFLEX</c>).</summary>
public enum ReflexMode
{
    Off = 0,
    On = 1,
    Boost = 2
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

    public UpscalerMode Upscaler { get; init; } = UpscalerMode.Auto;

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

    /// <summary>
    /// <c>auto</c>: the game's own light (nothing passed); <c>off</c>: no light; <c>RRGGBB</c>: a colour. Settings from
    /// before 0.7 stored <c>off</c> for the game's light on LarpCity runtimes (see <see cref="UserSettings.MigrateLightbar"/>).
    /// </summary>
    public string DualSenseLightbar { get; init; } = "auto";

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

    // Options below are used only by runtimes whose capabilities declare them (see IRuntimeAdapter.BuildInvocationPlan).
    // Null means "not set by LL": the runtime keeps its own default or what the user chose in its in-game menu.

    /// <summary>GPU memory budget cap in MiB (<c>--card-budget</c>).</summary>
    public int? CardBudgetMb { get; init; }

    /// <summary>Output size at startup: <c>WxH</c> or <c>4k</c>/<c>2160p</c>/<c>1440p</c>/<c>1080p</c>/<c>936p</c>/<c>720p</c>.</summary>
    public string? Resolution { get; init; }

    /// <summary>Render scale while upscaling: a named step (<c>quality</c>, <c>performance</c>, ...) or 0.33 to 1.0.</summary>
    public string? UpscalerScale { get; init; }

    /// <summary>Frame generation multiplier, 2 to 6 (runtimes without multipliers use 2x).</summary>
    public int? FrameGenMultiplier { get; init; }

    public ReflexMode? Reflex { get; init; }

    public bool DualSenseTouchpad { get; init; } = true;

    public bool DualSenseHaptics { get; init; } = true;

    /// <summary><c>strong</c>, <c>medium</c>, <c>weak</c> or <c>off</c>.</summary>
    public string DualSenseTriggerStrength { get; init; } = "strong";

    /// <summary>
    /// Language of the runtime's own menus (<c>--lang</c>): a runtime tag such as <c>pt-BR</c>,
    /// <see cref="FollowLauncherLanguage"/> for LL's own language, or null to leave it to the runtime.
    /// </summary>
    public string? RuntimeLanguage { get; init; }

    /// <summary>Values for the <c>LARP_*</c> options a runtime's manifest declares in <c>extraOptions</c>.</summary>
    public IReadOnlyDictionary<string, string> ExtraEnvironmentOptions { get; init; } = System.Collections.ObjectModel.ReadOnlyDictionary<string, string>.Empty;

    /// <summary><see cref="RuntimeLanguage"/> value that follows LL's interface language.</summary>
    public const string FollowLauncherLanguage = "launcher";

    public static LaunchProfile Default => new();
}

/// <summary>
/// Concrete CLI arguments, <c>LARP_*</c> environment variables, and <c>options.ini</c> entries produced by <see cref="LarpConfigMapper"/>.
/// </summary>
public sealed record LarpInvocationPlan(
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> EnvironmentVariables,
    IReadOnlyDictionary<string, string> OptionsIniValues);
