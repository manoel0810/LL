using System.Text.Json;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Diagnostics;
using LL.Core.Hardware;
using LL.Core.Runtimes;
using Xunit;

namespace LL.Tests.Runtimes;

/// <summary>
/// M3: the <c>larp.exe</c> invocation per runtime family. Expected values follow LarpCity's own
/// <c>docs/environment-variables.md</c> and launcher scripts.
/// </summary>
public sealed class RuntimeLaunchPlanningTests
{
    private const string Exe = @"C:\Games\GTA\game_scarlett_master.exe";

    private static readonly RuntimeManifest LarpAmd = RuntimeTestData.LoadBundled(RuntimeIds.LarpAmd);
    private static readonly RuntimeManifest LarpCity = RuntimeTestData.LoadBundled(RuntimeIds.LarpCity);
    private static readonly RuntimeAdapterRegistry Adapters = RuntimeAdapterRegistry.CreateDefault();

    private static readonly RuntimeLaunchContext WindowsNvidia = new("pt-BR", HostOs.Windows, GpuVendor.Nvidia);

    [Fact]
    public void LarpAmd_KeepsTheMapperPlanExactlyEvenWithRuntimeOnlyOptionsSet()
    {
        LaunchProfile profile = LaunchProfile.Default with
        {
            Console = ConsoleProfile.SeriesS,
            StreamBudgetMb = 2500,
            HdrEnabled = true,
            HdrMaxNits = 1000,
            CardBudgetMb = 6000,
            RuntimeLanguage = "de",
            Resolution = "not even valid",
            FrameGenMultiplier = 9,
            ExtraEnvironmentOptions = new Dictionary<string, string> { ["LARP_CVV"] = "1" }
        };

        LarpInvocationPlan expected = LarpConfigMapper.BuildInvocationPlan(profile, Exe).Value;
        LarpInvocationPlan actual = Plan(LarpAmd, profile);

        Assert.Equal(expected.Arguments, actual.Arguments);
        Assert.Equal(Sorted(expected.EnvironmentVariables), Sorted(actual.EnvironmentVariables));
        Assert.Equal(Sorted(expected.OptionsIniValues), Sorted(actual.OptionsIniValues));
    }

    [Fact]
    public void LarpCity_DefaultProfile_SetsOnlyWhatItsLaunchersSet()
    {
        LarpInvocationPlan plan = Plan(LarpCity, LaunchProfile.Default);

        Assert.Equal(["run", Exe, "--execute", "--", "-skipToIIS"], plan.Arguments);
        Assert.Equal(new Dictionary<string, string> { ["LARP_DISPLAY_MODE"] = "borderless" }, Sorted(plan.EnvironmentVariables));
        Assert.Equal(new Dictionary<string, string> { ["stream_budget"] = "default" }, Sorted(plan.OptionsIniValues));
    }

    [Fact]
    public void LarpCity_WindowsNvidiaSnapshot_EveryRuntimeOptionInItsDocumentedForm()
    {
        LaunchProfile profile = LaunchProfile.Default with
        {
            Console = ConsoleProfile.SeriesS,
            StreamBudgetMb = 2500,
            CardBudgetMb = 6000,
            RuntimeLanguage = LaunchProfile.FollowLauncherLanguage,
            DisplayMode = DisplayMode.Fullscreen,
            InputMode = InputControlMode.Mnk,
            Prompts = ButtonPromptStyle.Keys,
            MouseSensitivity = 1.5,
            VehicleAutoCenter = false,
            DualSenseLightbar = "#FF2E7E",
            Exposure = 0.25,
            HdrEnabled = true,
            HdrMaxNits = 1000,
            Upscaler = UpscalerMode.Dlss,
            UpscalerScale = "Quality",
            FrameGeneration = FrameGenerationMode.DlssG,
            FrameGenMultiplier = 3,
            Reflex = ReflexMode.Boost,
            Resolution = "1440p",
            DualSenseTouchpad = false,
            DualSenseHaptics = false,
            DualSenseTriggerStrength = "medium",
            MfgUnlocker = true,
            ExtraEnvironmentOptions = new Dictionary<string, string>
            {
                ["LARP_NO_TEARING"] = "on",
                ["LARP_CVV"] = "true",
                ["LARP_PACK_COPIES"] = "0", // AMD only
                ["LARP_WIN11"] = "0", // Linux only
                ["LARP_NOT_DECLARED"] = "1" // not in the manifest: never passed
            }
        };

        LarpInvocationPlan plan = Plan(LarpCity, profile, WindowsNvidia with { LauncherCulture = "en-US" });

        Assert.Equal(
            ["--lang", "en", "run", Exe, "--execute", "--console", "series-s", "--stream-budget", "2500", "--card-budget", "6000", "--", "-skipToIIS"],
            plan.Arguments);
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["LARP_CONTROLS"] = "mnk",
                ["LARP_CVV"] = "1",
                ["LARP_DISPLAY_MODE"] = "borderless",
                ["LARP_DS_HAPTICS"] = "0",
                ["LARP_DS_LIGHTBAR"] = "#FF2E7E",
                ["LARP_DS_TOUCHPAD"] = "0",
                ["LARP_DS_TRIGGER_STRENGTH"] = "medium",
                ["LARP_EXPOSURE"] = "0.25",
                ["LARP_FRAME_GENERATION"] = "3x",
                ["LARP_FRAME_GENERATOR"] = "dlss",
                ["LARP_HDR"] = "1",
                ["LARP_HDR_MAX_NITS"] = "1000",
                ["LARP_HDR_PAPER_WHITE"] = "150",
                ["LARP_MFG_UNLOCKER"] = "1",
                ["LARP_MOUSE_SENS"] = "1.5",
                ["LARP_NO_TEARING"] = "1",
                ["LARP_PROMPTS"] = "keys",
                ["LARP_REFLEX"] = "boost",
                ["LARP_RESOLUTION"] = "1440p",
                ["LARP_UPSCALER"] = "dlss",
                ["LARP_UPSCALER_SCALE"] = "quality",
                ["LARP_VEHICLE_AUTO_CENTER"] = "0"
            },
            Sorted(plan.EnvironmentVariables));
        Assert.Equal(new Dictionary<string, string> { ["stream_budget"] = "2500" }, Sorted(plan.OptionsIniValues));
    }

    [Fact]
    public void LarpCity_ExtraOptionsFollowTheHostGpuAndOs()
    {
        LaunchProfile profile = LaunchProfile.Default with
        {
            ExtraEnvironmentOptions = new Dictionary<string, string> { ["LARP_CVV"] = "1", ["LARP_PACK_COPIES"] = "0", ["LARP_WIN11"] = "0" }
        };

        IReadOnlyDictionary<string, string> amd = Plan(LarpCity, profile, new RuntimeLaunchContext(null, HostOs.Windows, GpuVendor.Amd)).EnvironmentVariables;
        IReadOnlyDictionary<string, string> arc = Plan(LarpCity, profile, new RuntimeLaunchContext(null, HostOs.Windows, GpuVendor.Intel)).EnvironmentVariables;
        IReadOnlyDictionary<string, string> proton = Plan(LarpCity, profile, new RuntimeLaunchContext(null, HostOs.Linux, GpuVendor.Amd)).EnvironmentVariables;

        Assert.Equal("0", amd["LARP_PACK_COPIES"]);
        Assert.False(amd.ContainsKey("LARP_CVV"));
        Assert.False(amd.ContainsKey("LARP_WIN11"));
        Assert.DoesNotContain(arc.Keys, static k => k is "LARP_CVV" or "LARP_PACK_COPIES" or "LARP_WIN11");
        Assert.Equal("0", proton["LARP_WIN11"]);
        Assert.Equal("0", proton["LARP_PACK_COPIES"]);
    }

    [Theory]
    [InlineData(UpscalerMode.Off, "off")]
    [InlineData(UpscalerMode.Dlss, "dlss")]
    [InlineData(UpscalerMode.Fsr, "fsr")]
    [InlineData(UpscalerMode.DittoSr, "dittosr")]
    [InlineData(UpscalerMode.Xess, null)]
    [InlineData(UpscalerMode.Auto, null)]
    public void LarpCity_UpscalerChoices(UpscalerMode upscaler, string? expected)
    {
        IReadOnlyDictionary<string, string> env = Plan(LarpCity, LaunchProfile.Default with { Upscaler = upscaler }).EnvironmentVariables;

        Assert.Equal(expected, env.GetValueOrDefault("LARP_UPSCALER"));
    }

    [Theory]
    [InlineData(FrameGenerationMode.Off, null, "off", null)]
    [InlineData(FrameGenerationMode.Xess2x, null, null, null)]
    [InlineData(FrameGenerationMode.Xess2x, 4, "4x", null)]
    [InlineData(FrameGenerationMode.Fsr2x, null, "2x", "fsr")]
    [InlineData(FrameGenerationMode.DlssG, 6, "6x", "dlss")]
    [InlineData(FrameGenerationMode.NativeMfg, null, null, null)]
    public void LarpCity_FrameGenerationChoices(FrameGenerationMode mode, int? multiplier, string? frames, string? generator)
    {
        IReadOnlyDictionary<string, string> env = Plan(LarpCity, LaunchProfile.Default with { FrameGeneration = mode, FrameGenMultiplier = multiplier }).EnvironmentVariables;

        Assert.Equal(frames, env.GetValueOrDefault("LARP_FRAME_GENERATION"));
        Assert.Equal(generator, env.GetValueOrDefault("LARP_FRAME_GENERATOR"));
    }

    [Fact]
    public void LarpCity_RefusesValuesItWouldNotRead()
    {
        (LaunchProfile Profile, string Code)[] cases =
        [
            (LaunchProfile.Default with { Resolution = "huge" }, "config.invalid_resolution"),
            (LaunchProfile.Default with { UpscalerScale = "2.0" }, "config.invalid_upscaler_scale"),
            (LaunchProfile.Default with { FrameGenMultiplier = 9 }, "config.invalid_frame_gen_multiplier"),
            (LaunchProfile.Default with { CardBudgetMb = 0 }, "config.invalid_card_budget"),
            (LaunchProfile.Default with { RuntimeLanguage = "xx" }, "config.invalid_runtime_language"),
            (LaunchProfile.Default with { DualSenseTriggerStrength = "max" }, "config.invalid_trigger_strength"),
            (LaunchProfile.Default with { ExtraEnvironmentOptions = new Dictionary<string, string> { ["LARP_NO_TEARING"] = "maybe" } }, "config.invalid_extra_option")
        ];

        foreach ((LaunchProfile profile, string code) in cases)
        {
            Result<LarpInvocationPlan> result = Adapters.Resolve(LarpCity).BuildInvocationPlan(LarpCity, profile, Exe, WindowsNvidia);
            Assert.Equal(code, result.Error?.Code);
        }

        Assert.Equal("config.missing_executable", Adapters.Resolve(LarpCity).BuildInvocationPlan(LarpCity, LaunchProfile.Default, " ", WindowsNvidia).Error?.Code);
    }

    [Theory]
    [InlineData(LaunchProfile.FollowLauncherLanguage, "pt-BR", "pt-BR")]
    [InlineData(LaunchProfile.FollowLauncherLanguage, "en-US", "en")]
    [InlineData(LaunchProfile.FollowLauncherLanguage, "pt-PT", "pt-BR")]
    [InlineData(LaunchProfile.FollowLauncherLanguage, "zh-Hant-TW", "zh-TW")]
    [InlineData(LaunchProfile.FollowLauncherLanguage, "zh-Hans", "zh-CN")]
    [InlineData(LaunchProfile.FollowLauncherLanguage, "ja-JP", null)]
    [InlineData(LaunchProfile.FollowLauncherLanguage, null, null)]
    [InlineData("PT-br", "en-US", "pt-BR")]
    [InlineData("auto", "en-US", "auto")]
    [InlineData("de-DE", "en-US", null)]
    [InlineData(null, "en-US", null)]
    public void RuntimeLanguage_ResolvesToTheRuntimesTags(string? requested, string? culture, string? expected) =>
        Assert.Equal(expected, RuntimeLanguageTags.Resolve(requested, culture));

    [Fact]
    public void RuntimeLanguage_FollowingAnUnsupportedLauncherLanguagePassesNoFlag()
    {
        Result<LarpInvocationPlan> plan = Adapters.Resolve(LarpCity).BuildInvocationPlan(
            LarpCity, LaunchProfile.Default with { RuntimeLanguage = LaunchProfile.FollowLauncherLanguage }, Exe, WindowsNvidia with { LauncherCulture = "ja-JP" });

        Assert.True(plan.IsSuccess);
        Assert.DoesNotContain("--lang", plan.Value.Arguments);
    }

    [Fact]
    public void UserEnv_TakesOnlyLarpVariablesAndReportsTheRest()
    {
        const string text = """
            # my overrides
            LARP_HDR=1
            export LARP_UPSCALER_SCALE="ultra quality"
              LARP_DS_LIGHTBAR = 'amber'
            PATH=C:\evil
            larp_lowercase=1
            LARP_DATA_DIR=D:\elsewhere
            not a variable

            LARP_EMPTY=
            """;

        UserEnvOverrides parsed = UserEnvFile.Parse(text);

        Assert.Equal(
            new Dictionary<string, string>
            {
                ["LARP_DS_LIGHTBAR"] = "amber",
                ["LARP_EMPTY"] = string.Empty,
                ["LARP_HDR"] = "1",
                ["LARP_UPSCALER_SCALE"] = "ultra quality"
            },
            Sorted(parsed.Variables));
        Assert.Equal([5, 6, 7, 8], parsed.IgnoredLines);
        Assert.Same(UserEnvOverrides.Empty, UserEnvFile.Parse(null));
    }

    [Fact]
    public void LarpCityPreset_FollowsItsVramTable()
    {
        HardwareProfile rtx4070 = RuntimeTestData.Hardware(HostOs.Windows, GpuVendor.Nvidia) with { GpuArchitecture = GpuArchitecture.NvidiaRtx40, VramMb = 12_288 };
        HardwareProfile rx7900 = RuntimeTestData.Hardware(HostOs.Windows, GpuVendor.Amd) with { GpuArchitecture = GpuArchitecture.AmdRdna3, VramMb = 20_480 };
        HardwareProfile arc = RuntimeTestData.Hardware(HostOs.Windows, GpuVendor.Intel) with { GpuArchitecture = GpuArchitecture.IntelArc, VramMb = 16_384 };
        LaunchProfile baseline = LaunchProfile.Default with { InputMode = InputControlMode.Pad, MouseSensitivity = 2.0 };

        LaunchProfile nvidia = Adapters.Resolve(LarpCity).RecommendProfile(LarpCity, rtx4070, baseline);
        LaunchProfile amd = Adapters.Resolve(LarpCity).RecommendProfile(LarpCity, rx7900, baseline);
        LaunchProfile intel = Adapters.Resolve(LarpCity).RecommendProfile(LarpCity, arc, baseline);

        Assert.Equal((ConsoleProfile.SeriesS, UpscalerMode.Dlss, ReflexMode.On), (nvidia.Console, nvidia.Upscaler, nvidia.Reflex));
        Assert.Equal((ConsoleProfile.SeriesX, UpscalerMode.Fsr, (ReflexMode?)null), (amd.Console, amd.Upscaler, amd.Reflex));
        Assert.Equal(UpscalerMode.Fsr, intel.Upscaler); // LarpCity has no XeSS upscaler
        Assert.Equal("auto", nvidia.DualSenseLightbar);
        Assert.Equal((InputControlMode.Pad, 2.0), (nvidia.InputMode, nvidia.MouseSensitivity));

        // larp-amd keeps its own preset: 12 GB is enough for Series X there.
        Assert.Equal(ConsoleProfile.SeriesX, Adapters.Resolve(LarpAmd).RecommendProfile(LarpAmd, rtx4070, baseline).Console);
    }

    [Theory]
    [InlineData(-2005270523, null, "crash.larpcity_device_removed", RecommendedFixAction.RaiseNvidiaShaderHeap)]
    [InlineData(-2005270522, null, "crash.larpcity_device_removed", RecommendedFixAction.RaiseNvidiaShaderHeap)]
    [InlineData(1, "Error: GPU device removed 0x887A0005", "crash.larpcity_device_removed", RecommendedFixAction.RaiseNvidiaShaderHeap)]
    [InlineData(-1073740791, null, "crash.larpcity_no_host_copy", RecommendedFixAction.ForceHighPerformanceGpu)]
    [InlineData(1, "(WaterTarget): no host copy of the texture; stopping", "crash.larpcity_no_host_copy", RecommendedFixAction.ForceHighPerformanceGpu)]
    [InlineData(-1073741819, null, "crash.larpcity_amd_shader_compiler", RecommendedFixAction.UpdateRuntime)]
    [InlineData(-2147483645, null, "crash.larpcity_breakpoint", RecommendedFixAction.CheckGameFiles)]
    [InlineData(78, null, "crash.larpcity_no_raytracing", RecommendedFixAction.None)]
    [InlineData(1, "memory allocation of 1048576 bytes failed", "crash.out_of_memory", RecommendedFixAction.EnableSystemManagedPageFile)]
    [InlineData(7, null, "crash.unknown_exit", RecommendedFixAction.BundleSanitizedLogs)]
    public void LarpCityCrashAdvice_FollowsItsTroubleshootingGuide(int exitCode, string? log, string key, RecommendedFixAction action)
    {
        CrashAdvice advice = Adapters.Resolve(LarpCity).AnalyzeCrash(LarpCity, exitCode, log);

        Assert.Equal((key, action), (advice.LocalizationKey, advice.RecommendedAction));
        Assert.Equal(exitCode.ToString(System.Globalization.CultureInfo.InvariantCulture), advice.Parameters["exitCode"]);
    }

    [Fact]
    public void CrashAdvice_LarpAmdIsUnchangedAndEveryLarpCityKeyIsTranslated()
    {
        foreach (int exitCode in new[] { -2005270523, -1073741819, -2147483645, 5 })
        {
            Assert.Equal(new CrashAdvisor().Analyze(exitCode).LocalizationKey, Adapters.Resolve(LarpAmd).AnalyzeCrash(LarpAmd, exitCode).LocalizationKey);
        }

        foreach (string locale in new[] { "pt-BR", "en-US" })
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RuntimeTestData.RepoRoot, "locales", $"{locale}.json")));
            foreach (string key in new[] { "crash.larpcity_device_removed", "crash.larpcity_no_host_copy", "crash.larpcity_amd_shader_compiler", "crash.larpcity_breakpoint", "crash.larpcity_no_raytracing" })
            {
                Assert.True(doc.RootElement.TryGetProperty(key, out JsonElement value) && value.GetString()!.Contains("{exitCode}", StringComparison.Ordinal), $"{locale}: {key}");
            }
        }
    }

    private static LarpInvocationPlan Plan(RuntimeManifest manifest, LaunchProfile profile, RuntimeLaunchContext? context = null)
    {
        Result<LarpInvocationPlan> result = Adapters.Resolve(manifest).BuildInvocationPlan(manifest, profile, Exe, context ?? WindowsNvidia);
        Assert.True(result.IsSuccess, result.Error?.Message);
        return result.Value;
    }

    private static SortedDictionary<string, string> Sorted(IReadOnlyDictionary<string, string> values) => new(values.ToDictionary(), StringComparer.Ordinal);
}
