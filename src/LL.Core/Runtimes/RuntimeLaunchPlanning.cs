using System.Globalization;
using System.Text.RegularExpressions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Hardware;

namespace LL.Core.Runtimes;

/// <summary>What the launch plan may depend on besides the profile: LL's interface language and the host.</summary>
public sealed record RuntimeLaunchContext(
    string? LauncherCulture = null,
    HostOs Os = HostOs.Unknown,
    GpuVendor GpuVendor = GpuVendor.Unknown)
{
    public static RuntimeLaunchContext None { get; } = new();
}

/// <summary>Languages accepted by LarpCity's <c>--lang</c> / <c>LARP_LANGUAGE</c> (its F10 language menu).</summary>
public static class RuntimeLanguageTags
{
    public static IReadOnlyList<string> Supported { get; } =
        ["auto", "en", "de", "fr", "es", "it", "pl", "pt-BR", "ru", "tr", "zh-CN", "zh-TW"];

    /// <summary>
    /// The runtime tag for a profile's <see cref="LaunchProfile.RuntimeLanguage"/>: an explicit tag is matched as
    /// given; <see cref="LaunchProfile.FollowLauncherLanguage"/> maps LL's culture (<c>en-US</c> → <c>en</c>,
    /// <c>zh-Hant</c> → <c>zh-TW</c>, ...). Null when nothing should be passed or nothing matches.
    /// </summary>
    public static string? Resolve(string? requested, string? launcherCulture)
    {
        if (string.IsNullOrWhiteSpace(requested))
        {
            return null;
        }

        bool follow = string.Equals(requested.Trim(), LaunchProfile.FollowLauncherLanguage, StringComparison.OrdinalIgnoreCase);
        string? candidate = follow ? launcherCulture?.Trim() : requested.Trim();
        if (string.IsNullOrEmpty(candidate))
        {
            return null;
        }

        string? exact = Supported.FirstOrDefault(t => string.Equals(t, candidate, StringComparison.OrdinalIgnoreCase));
        if (exact is not null || !follow)
        {
            return exact;
        }

        string[] parts = candidate.Split('-', '_');
        string language = parts[0].ToLowerInvariant();
        if (language == "zh")
        {
            bool traditional = parts.Skip(1).Any(static p => p.ToUpperInvariant() is "HANT" or "TW" or "HK" or "MO");
            return traditional ? "zh-TW" : "zh-CN";
        }

        return language == "pt"
            ? "pt-BR"
            : Supported.FirstOrDefault(t => string.Equals(t, language, StringComparison.Ordinal));
    }
}

/// <summary>Variables read from an installation's <c>user.env</c>, plus the line numbers that were not used.</summary>
public sealed record UserEnvOverrides(IReadOnlyDictionary<string, string> Variables, IReadOnlyList<int> IgnoredLines)
{
    public static UserEnvOverrides Empty { get; } = new(new Dictionary<string, string>(), []);
}

/// <summary>
/// <c>user.env</c>: the user's own <c>LARP_*</c> overrides kept beside the runtime (UPDATE packages never replace it).
/// One <c>KEY=VALUE</c> per line, <c>#</c> comments, an optional <c>export</c> prefix and one pair of quotes around the
/// value. Only <c>LARP_*</c> names are taken, so the file can never change <c>PATH</c> or similar, and the folders LL
/// manages (<c>LARP_DATA_DIR</c>, <c>LARP_CACHE_DIR</c>) are ignored.
/// </summary>
public static partial class UserEnvFile
{
    public const string FileName = "user.env";

    public const int MaxBytes = 64 * 1024;

    private static readonly HashSet<string> ManagedByLauncher = new(StringComparer.Ordinal) { "LARP_DATA_DIR", "LARP_CACHE_DIR" };

    public static UserEnvOverrides Parse(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return UserEnvOverrides.Empty;
        }

        Dictionary<string, string> variables = new(StringComparer.Ordinal);
        List<int> ignored = [];
        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith("export ", StringComparison.Ordinal))
            {
                line = line["export ".Length..].TrimStart();
            }

            int equals = line.IndexOf('=', StringComparison.Ordinal);
            string key = equals > 0 ? line[..equals].Trim() : string.Empty;
            if (!KeyPattern().IsMatch(key) || ManagedByLauncher.Contains(key))
            {
                ignored.Add(i + 1);
                continue;
            }

            variables[key] = Unquote(line[(equals + 1)..].Trim());
        }

        return new UserEnvOverrides(variables, ignored);
    }

    private static string Unquote(string value) =>
        value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0]
            ? value[1..^1]
            : value;

    [GeneratedRegex("^LARP_[A-Z0-9_]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();
}

/// <summary>
/// Builds the <c>larp.exe</c> invocation for each runtime family. The <c>larp-amd</c> lineage keeps
/// <see cref="LarpConfigMapper"/> as it is; LarpCity reads every <c>LARP_*</c> as an override of its in-game F10
/// settings, so its plan sets only what the user changed in LL. Runtime-only flags are added when the manifest's
/// capabilities declare them, and only then are their values checked.
/// </summary>
public static partial class RuntimeLaunchPlanner
{
    private const int MaxBudgetMb = 1_048_576;

    private static readonly string[] UpscalerScaleNames =
        ["native", "ultra quality", "quality", "balanced", "performance", "ultra performance"];

    private static readonly string[] TriggerStrengths = ["strong", "medium", "weak", "off"];

    /// <summary>
    /// For runtimes whose <c>LARP_MFG_UNLOCKER</c> names the DLL (<see cref="RuntimeCapabilities.MfgUnlockerTakesDllPath"/>):
    /// replaces LL's <c>0</c>/<c>1</c> switch with the DLL path, or removes it when the unlocker is off or not installed.
    /// </summary>
    public static void ApplyMfgUnlockerPath(
        RuntimeCapabilities capabilities,
        IDictionary<string, string> environment,
        string programDirectory,
        Func<string, bool> fileExists)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(fileExists);
        if (!capabilities.MfgUnlockerTakesDllPath)
        {
            return;
        }

        bool wanted = environment.TryGetValue("LARP_MFG_UNLOCKER", out string? flag) && flag == "1";
        string? ownDll = environment.TryGetValue("LARP_MFG_UNLOCKER_DLL", out string? own) && !string.IsNullOrWhiteSpace(own) ? own.Trim() : null;
        environment.Remove("LARP_MFG_UNLOCKER");
        environment.Remove("LARP_MFG_UNLOCKER_DLL");
        if (!wanted)
        {
            return;
        }

        string dll = ownDll ?? Path.Combine(programDirectory, "mfg", "MFGUnlocker.dll");
        if (fileExists(dll))
        {
            environment["LARP_MFG_UNLOCKER"] = dll;
        }
    }

    /// <summary><c>larp-amd</c> and catalog forks of it: the mapper's plan plus the flags the runtime declares.</summary>
    public static Result<LarpInvocationPlan> BuildLarpAmdLineage(
        RuntimeManifest manifest,
        LaunchProfile profile,
        string gameExecutablePath,
        RuntimeLaunchContext context)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(context);

        Result<LarpInvocationPlan> basePlan = LarpConfigMapper.BuildInvocationPlan(profile, gameExecutablePath);
        return basePlan.IsFailure ? basePlan : ApplyRuntimeExtras(manifest, profile, basePlan.Value, context);
    }

    /// <summary>LarpCity: same command line as its <c>series-x.cmd</c> / <c>series-s.cmd</c>, environment only for choices made in LL.</summary>
    public static Result<LarpInvocationPlan> BuildLarpCity(
        RuntimeManifest manifest,
        LaunchProfile profile,
        string gameExecutablePath,
        RuntimeLaunchContext context)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(context);

        Result<LarpInvocationPlan> basePlan = LarpConfigMapper.BuildInvocationPlan(profile, gameExecutablePath);
        if (basePlan.IsFailure)
        {
            return basePlan;
        }

        RuntimeCapabilities caps = manifest.Capabilities;
        Dictionary<string, string> env = new(StringComparer.Ordinal)
        {
            // Every LarpCity launcher sets the display mode; its "fullscreen" is the same borderless switch.
            ["LARP_DISPLAY_MODE"] = profile.DisplayMode == DisplayMode.Windowed ? "windowed" : "borderless"
        };

        void SetWhen(bool condition, string name, string value)
        {
            if (condition)
            {
                env[name] = value;
            }
        }

        SetWhen(profile.InputMode != InputControlMode.Auto, "LARP_CONTROLS", profile.InputMode == InputControlMode.Mnk ? "mnk" : "pad");
        SetWhen(profile.Prompts != ButtonPromptStyle.Auto, "LARP_PROMPTS", profile.Prompts switch
        {
            ButtonPromptStyle.Xbox => "xbox",
            ButtonPromptStyle.PlayStation => "playstation",
            _ => "keys"
        });
        double sensitivity = Math.Clamp(profile.MouseSensitivity, 0.1, 10.0);
        SetWhen(Math.Abs(sensitivity - 1.0) > 0.0001, "LARP_MOUSE_SENS", sensitivity.ToString("0.##", CultureInfo.InvariantCulture));
        SetWhen(profile.MouseInvertY, "LARP_MOUSE_INVERT_Y", "1");
        SetWhen(profile.WheelScrollInvert, "LARP_WHEEL_SCROLL_INVERT", "1");
        SetWhen(!profile.VehicleAutoCenter, "LARP_VEHICLE_AUTO_CENTER", "0");
        SetWhen(!profile.DualSenseTriggers, "LARP_DS_TRIGGERS", "0");

        // Unset, LarpCity's light bar follows the title (police lights, character colours); "off" is LL's shared
        // default, so only an explicit colour is passed.
        string lightbar = profile.DualSenseLightbar?.Trim() ?? string.Empty;
        // "off" turns the light off (LarpCity reads it like larp-amd); "auto" leaves the game's own light.
        SetWhen(lightbar.Length > 0 && !lightbar.Equals("auto", StringComparison.OrdinalIgnoreCase), "LARP_DS_LIGHTBAR", lightbar);

        string darkTitle = profile.DarkTitle?.Trim() ?? string.Empty;
        SetWhen(darkTitle.Length > 0 && !darkTitle.Equals("auto", StringComparison.OrdinalIgnoreCase), "LARP_DARK_TITLE", darkTitle);
        double exposure = Math.Clamp(profile.Exposure, -2.0, 2.0);
        SetWhen(Math.Abs(exposure) > 0.0001, "LARP_EXPOSURE", exposure.ToString("0.##", CultureInfo.InvariantCulture));

        if (profile.HdrEnabled)
        {
            env["LARP_HDR"] = "1";
            env["LARP_HDR_PAPER_WHITE"] = Math.Clamp(profile.HdrPaperWhiteNits, 80, 500).ToString(CultureInfo.InvariantCulture);
            SetWhen(profile.HdrMaxNits is >= 200 and <= 10000, "LARP_HDR_MAX_NITS", profile.HdrMaxNits.GetValueOrDefault().ToString(CultureInfo.InvariantCulture));
        }

        SetWhen(profile.NoMods, "LARP_NO_MODS", "1");
        SetWhen(profile.AmdGlassPrepass, "LARP_AMD_GLASS_PREPASS", "1");
        SetWhen(profile.LowLatency == LowLatencyMode.On, "LARP_ANTILAG2", "1");
        string leaveOut = string.Join(',', profile.LeaveOutHashes.Where(static h => !string.IsNullOrWhiteSpace(h)).Select(static h => h.Trim()));
        SetWhen(leaveOut.Length > 0, "LARP_LEAVE_OUT", leaveOut);
        SetWhen(profile.MfgUnlocker, "LARP_MFG_UNLOCKER", "1");
        SetWhen(!string.IsNullOrWhiteSpace(profile.MfgUnlockerDllPath), "LARP_MFG_UNLOCKER_DLL", profile.MfgUnlockerDllPath?.Trim() ?? string.Empty);
        SetWhen(!profile.FgHudless, "LARP_FG_HUDLESS", "0");

        string? upscaler = profile.Upscaler switch
        {
            UpscalerMode.Off => "off",
            UpscalerMode.Dlss => "dlss",
            UpscalerMode.Fsr => "fsr",
            UpscalerMode.DittoSr when caps.SupportsDittoSrUpscaler => "dittosr",
            _ => null // XeSS is not one of LarpCity's upscalers; Auto leaves it to the runtime.
        };
        SetWhen(upscaler is not null, "LARP_UPSCALER", upscaler ?? string.Empty);

        Result<int?> multiplier = caps.SupportsFrameGenMultiplier
            ? Validate(profile.FrameGenMultiplier, static m => m is >= 2 and <= 6, "config.invalid_frame_gen_multiplier", "Frame generation multiplier must be 2 to 6.")
            : Result<int?>.Success(null);
        if (multiplier.IsFailure)
        {
            return Result<LarpInvocationPlan>.Failure(multiplier.Error!);
        }

        string? generator = profile.FrameGeneration switch
        {
            FrameGenerationMode.DlssG => "dlss",
            FrameGenerationMode.Fsr2x => "fsr",
            _ => null // XeSS FG is larp-amd's; NativeMfg is the MFG Unlocker switch above.
        };
        if (profile.FrameGeneration == FrameGenerationMode.Off)
        {
            env["LARP_FRAME_GENERATION"] = "off";
        }
        else if (generator is not null || multiplier.Value is not null)
        {
            env["LARP_FRAME_GENERATION"] = string.Create(CultureInfo.InvariantCulture, $"{multiplier.Value ?? 2}x");
            SetWhen(generator is not null, "LARP_FRAME_GENERATOR", generator ?? string.Empty);
        }

        if (caps.SupportsReflexModes && profile.Reflex is { } reflex)
        {
            env["LARP_REFLEX"] = reflex switch
            {
                ReflexMode.Off => "off",
                ReflexMode.Boost => "boost",
                _ => "on"
            };
        }

        if (!string.IsNullOrWhiteSpace(profile.Resolution))
        {
            string resolution = profile.Resolution.Trim();
            if (!ResolutionPattern().IsMatch(resolution))
            {
                return Result<LarpInvocationPlan>.Failure(
                    "config.invalid_resolution",
                    $"Resolution '{resolution}' is not WxH or one of 4k, 2160p, 1440p, 1080p, 936p, 720p.");
            }

            env["LARP_RESOLUTION"] = resolution;
        }

        if (!string.IsNullOrWhiteSpace(profile.UpscalerScale))
        {
            string scale = profile.UpscalerScale.Trim();
            bool named = UpscalerScaleNames.Contains(scale, StringComparer.OrdinalIgnoreCase);
            bool numeric = double.TryParse(scale, NumberStyles.Float, CultureInfo.InvariantCulture, out double factor) && factor is >= 0.33 and <= 1.0;
            if (!named && !numeric)
            {
                return Result<LarpInvocationPlan>.Failure(
                    "config.invalid_upscaler_scale",
                    $"Upscaler scale '{scale}' must be {string.Join(", ", UpscalerScaleNames)} or 0.33 to 1.0.");
            }

            env["LARP_UPSCALER_SCALE"] = named ? scale.ToLowerInvariant() : scale;
        }

        SetWhen(caps.SupportsDualSenseTouchpad && !profile.DualSenseTouchpad, "LARP_DS_TOUCHPAD", "0");
        if (caps.SupportsDualSenseHaptics)
        {
            SetWhen(!profile.DualSenseHaptics, "LARP_DS_HAPTICS", "0");
            string strength = string.IsNullOrWhiteSpace(profile.DualSenseTriggerStrength) ? "strong" : profile.DualSenseTriggerStrength.Trim().ToLowerInvariant();
            if (!TriggerStrengths.Contains(strength, StringComparer.Ordinal))
            {
                return Result<LarpInvocationPlan>.Failure(
                    "config.invalid_trigger_strength",
                    $"Trigger strength '{strength}' must be one of {string.Join(", ", TriggerStrengths)}.");
            }

            SetWhen(strength != "strong", "LARP_DS_TRIGGER_STRENGTH", strength);
        }

        // LarpCity's options.ini schema is not LL's: only stream_budget is documented there, so nothing else is written.
        Dictionary<string, string> ini = new(StringComparer.OrdinalIgnoreCase)
        {
            ["stream_budget"] = basePlan.Value.OptionsIniValues.TryGetValue("stream_budget", out string? budget) ? budget : "default"
        };

        return ApplyRuntimeExtras(manifest, profile, new LarpInvocationPlan(basePlan.Value.Arguments, env, ini), context);
    }

    /// <summary>Capability-gated additions every family shares: <c>--card-budget</c>, <c>--lang</c> and manifest extra options.</summary>
    private static Result<LarpInvocationPlan> ApplyRuntimeExtras(
        RuntimeManifest manifest,
        LaunchProfile profile,
        LarpInvocationPlan plan,
        RuntimeLaunchContext context)
    {
        RuntimeCapabilities caps = manifest.Capabilities;
        List<string> args = [.. plan.Arguments];
        Dictionary<string, string> env = new(plan.EnvironmentVariables, StringComparer.Ordinal);

        if (caps.SupportsCardBudgetFlag && profile.CardBudgetMb is { } cardBudget)
        {
            if (cardBudget is < 1 or > MaxBudgetMb)
            {
                return Result<LarpInvocationPlan>.Failure(
                    "config.invalid_card_budget",
                    $"Card budget must be 1 to {MaxBudgetMb} MiB.");
            }

            // Options of "run" go before the "--" that starts the title's own arguments.
            int separator = args.IndexOf("--");
            args.InsertRange(separator < 0 ? args.Count : separator, ["--card-budget", cardBudget.ToString(CultureInfo.InvariantCulture)]);
        }

        if (caps.SupportsLangFlag && !string.IsNullOrWhiteSpace(profile.RuntimeLanguage))
        {
            string? tag = RuntimeLanguageTags.Resolve(profile.RuntimeLanguage, context.LauncherCulture);
            bool follow = string.Equals(profile.RuntimeLanguage.Trim(), LaunchProfile.FollowLauncherLanguage, StringComparison.OrdinalIgnoreCase);
            if (tag is null && !follow)
            {
                return Result<LarpInvocationPlan>.Failure(
                    "config.invalid_runtime_language",
                    $"'{profile.RuntimeLanguage}' is not one of {string.Join(", ", RuntimeLanguageTags.Supported)}.");
            }

            if (tag is not null)
            {
                // --lang is a global option of larp.exe, so it comes before the subcommand.
                args.InsertRange(0, ["--lang", tag]);
            }
        }

        foreach (RuntimeExtraOption option in manifest.ExtraOptions)
        {
            if (!profile.ExtraEnvironmentOptions.TryGetValue(option.Key, out string? raw) || !AppliesTo(option, context))
            {
                continue;
            }

            Result<string> value = NormalizeExtraOption(option, raw);
            if (value.IsFailure)
            {
                return Result<LarpInvocationPlan>.Failure(value.Error!);
            }

            env[option.Key] = value.Value;
        }

        // What the runtime does not read is not passed (a VODKA reads mouse settings from bindings.ini, not LARP_*).
        foreach (string variable in manifest.UnreadEnvironment ?? [])
        {
            env.Remove(variable);
        }

        return Result<LarpInvocationPlan>.Success(new LarpInvocationPlan(args, env, plan.OptionsIniValues));
    }

    /// <summary>An extra option is offered and applied only on the OS and GPU vendors it names (any when it names none or the host is unknown).</summary>
    public static bool AppliesTo(RuntimeExtraOption option, RuntimeLaunchContext context) =>
        (option.OperatingSystems is not { Count: > 0 } || context.Os == HostOs.Unknown || option.OperatingSystems.Contains(context.Os)) &&
        (option.GpuVendors is not { Count: > 0 } || context.GpuVendor == GpuVendor.Unknown || option.GpuVendors.Contains(context.GpuVendor));

    private static Result<string> NormalizeExtraOption(RuntimeExtraOption option, string? raw)
    {
        string value = raw?.Trim() ?? string.Empty;
        string? normalized = option.Type switch
        {
            RuntimeOptionType.Bool => value.ToLowerInvariant() switch
            {
                "1" or "true" or "on" => "1",
                "0" or "false" or "off" => "0",
                _ => null
            },
            RuntimeOptionType.Int => long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long number)
                ? number.ToString(CultureInfo.InvariantCulture)
                : null,
            RuntimeOptionType.Enum => option.AllowedValues?.FirstOrDefault(a => string.Equals(a, value, StringComparison.OrdinalIgnoreCase)),
            _ => value.Length is > 0 and <= 1024 && !value.Any(char.IsControl) ? value : null
        };

        return normalized is null
            ? Result<string>.Failure("config.invalid_extra_option", $"'{value}' is not a valid value for {option.Key}.")
            : Result<string>.Success(normalized);
    }

    private static Result<int?> Validate(int? value, Func<int, bool> isValid, string code, string message) =>
        value is { } v && !isValid(v) ? Result<int?>.Failure(code, message) : Result<int?>.Success(value);

    [GeneratedRegex(@"^(?:\d{3,5}x\d{3,5}|4k|2160p|1440p|1080p|936p|720p)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ResolutionPattern();
}
