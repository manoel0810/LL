using LL.Core.Runtimes;

namespace LL.Core.Configuration;

/// <summary>Environment derived from a package's <c>options.ini</c>, plus an optional empty shader-replace folder to create.</summary>
public sealed record LarpOptionsEnvironment(
    IReadOnlyDictionary<string, string> Variables,
    string? EmptyShaderReplaceDirectory);

/// <summary>
/// Mirrors the <c>options.ini</c> → <c>LARP_*</c> translation of the upstream <c>bin/launch.ps1</c>
/// (what <c>series-x.cmd</c> / <c>series-s.cmd</c> run): <c>larp.exe</c> itself never reads <c>options.ini</c>,
/// so a launcher that skips this step silently ignores every option. Values left at their default set nothing.
/// </summary>
public static class LarpOptionsEnvironmentMapper
{
    /// <param name="logsDirectory">Where <c>fg_record = on</c> writes its frames (<c>logs/fg-record</c>); without it the recording is not turned on.</param>
    public static LarpOptionsEnvironment Build(IniDocument? options, string binDirectory, bool xessAvailable, string? logsDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(binDirectory);

        Dictionary<string, string> opt = new(StringComparer.OrdinalIgnoreCase)
        {
            ["frame_rate"] = "default",
            ["wave_lanes"] = "default",
            ["darner_mouse"] = "default",
            ["fsr_fg_version"] = "default",
            ["gpu_debug"] = "on",
            ["mesh_counts"] = "default",
            ["heap_first_lane"] = "default",
            ["audio_gain"] = "default",
            ["audio_reverb"] = "on",
            ["byte_views"] = "default",
            ["shader_replace"] = "on",
            ["pipeline_wait"] = "full",
            ["cpu_cores"] = "fast",
            ["compile_threads"] = "max",
            ["leave_out"] = "none",
            ["fg_hudless"] = "on",
            ["heap_nonuniform"] = "default",
            ["no_live_quads"] = "default",
            ["amd_leave_out"] = "default",
            ["defer_discards"] = "off",
            ["pipeline_hold"] = "all",
            ["fg_proxy"] = "off",
            ["antilag2"] = "menu",
            ["xess_fg"] = "off",
            ["game_taa"] = "auto",
            ["prompts"] = "auto",
            ["bindings_only"] = "off",
            ["fg_record"] = "off",
            ["fg_car_fix"] = "on",
            ["fg_edge_fix"] = "off",
            ["join_wake"] = "off"
        };

        if (options is not null)
        {
            foreach (string key in opt.Keys.ToArray())
            {
                if (options.GetValue(key) is { } value && !string.IsNullOrWhiteSpace(value))
                {
                    opt[key] = value.Trim().ToLowerInvariant();
                }
            }
        }

        Dictionary<string, string> env = new(StringComparer.Ordinal)
        {
            ["LARP_DLSS_PATH"] = Path.Combine(binDirectory, "dlss"),
            ["LARP_FSR_PATH"] = Path.Combine(binDirectory, "fsr")
        };

        void SetWhen(bool condition, string name, string value)
        {
            if (condition)
            {
                env[name] = value;
            }
        }

        SetWhen(opt["frame_rate"] != "default", "LARP_FRAME_RATE", opt["frame_rate"]);
        SetWhen(opt["wave_lanes"] != "default", "LARP_HOST_MAX_WAVE", opt["wave_lanes"]);
        SetWhen(opt["darner_mouse"] == "on", "LARP_MNK", "1");
        SetWhen(opt["fsr_fg_version"] != "default", "LARP_FSR_FG_VERSION", opt["fsr_fg_version"]);
        SetWhen(opt["gpu_debug"] == "on", "LARP_D3D12_DRED", "1");
        SetWhen(opt["pipeline_wait"] != "full", "LARP_PIPELINE_WAIT_MS", opt["pipeline_wait"]);
        SetWhen(opt["cpu_cores"] != "fast", "LARP_CORES", opt["cpu_cores"]);
        SetWhen(opt["compile_threads"] != "default", "LARP_PRELOAD_THREADS", opt["compile_threads"]);
        SetWhen(opt["leave_out"] != "none", "LARP_LEAVE_OUT", opt["leave_out"]);
        SetWhen(opt["fg_hudless"] == "off", "LARP_FG_HUDLESS", "0");
        SetWhen(opt["heap_nonuniform"] != "default", "LARP_HEAP_NONUNIFORM", opt["heap_nonuniform"]);
        SetWhen(opt["mesh_counts"] == "exact", "LARP_MESH_COUNTS", "exact");

        if (opt["no_live_quads"] == "off")
        {
            env["LARP_NO_LIVE_QUADS"] = "0";
        }
        else if (opt["no_live_quads"] != "default")
        {
            env["LARP_NO_LIVE_QUADS"] = opt["no_live_quads"];
        }

        SetWhen(opt["amd_leave_out"] != "default", "LARP_AMD_LEAVE_OUT", opt["amd_leave_out"]);
        SetWhen(opt["defer_discards"] == "on", "LARP_DEFER_DISCARDS", "1");
        SetWhen(opt["pipeline_hold"] == "drawn", "LARP_PIPELINE_HOLD", "drawn");
        SetWhen(opt["fg_proxy"] == "on", "LARP_FSR_FG_PROXY", "1");

        // XeSS FG needs Intel's SDK DLLs in bin/xess (the upstream script downloads them; LL only uses them when present).
        if (xessAvailable && opt["xess_fg"] != "off")
        {
            env["LARP_XESS_FG"] = opt["xess_fg"];
            env["LARP_XESS_PATH"] = Path.Combine(binDirectory, "xess");
        }

        SetWhen(opt["game_taa"] == "keep", "LARP_KEEP_GAME_TAA", "1");
        SetWhen(opt["bindings_only"] == "on", "LARP_BINDINGS_ONLY", "1");
        SetWhen(opt["prompts"] != "auto", "LARP_PROMPTS", opt["prompts"]);
        SetWhen(opt["antilag2"] == "on", "LARP_ANTILAG2", "1");
        SetWhen(opt["antilag2"] == "off", "LARP_ANTILAG2", "0");
        SetWhen(opt["heap_first_lane"] == "on", "LARP_HEAP_FIRST_LANE", "1");
        SetWhen(opt["heap_first_lane"] == "off", "LARP_HEAP_FIRST_LANE", "0");
        SetWhen(opt["audio_gain"] != "default", "LARP_DSP_GAIN", opt["audio_gain"]);
        SetWhen(opt["audio_reverb"] == "off", "LARP_DSP_CONVOLVE", "0");
        // byte_views is not translated: larp-amd stopped reading LARP_BYTE_VIEWS (4.6.1 and 4.7 do not know it).

        // From larp-amd 4.7 (launch2.ps1), only where the file names the key, so older runtimes start as before
        // (4.7 passes LARP_FG_EDGE_FIX=0 and LARP_RECORD_PRIORITY even at their defaults).
        bool Names(string key) => options?.GetValue(key) is not null;
        SetWhen(Names("fg_record") && opt["fg_record"] == "on" && !string.IsNullOrWhiteSpace(logsDirectory), "LARP_FG_RECORD", Path.Combine(logsDirectory ?? string.Empty, "fg-record"));
        SetWhen(Names("fg_car_fix") && opt["fg_car_fix"] == "off", "LARP_FG_CAR_FIX", "0");
        SetWhen(Names("fg_edge_fix") && opt["fg_edge_fix"] == "off", "LARP_FG_EDGE_FIX", "0");
        if (Names("join_wake") && opt["join_wake"] != "off")
        {
            env["LARP_JOIN_WAKE"] = opt["join_wake"] == "on" ? "1" : opt["join_wake"];
        }

        string? priority = options?.GetValue("record_priority")?.Trim().ToLowerInvariant();
        if (priority is "off" or "on" or "all" or "key")
        {
            env["LARP_RECORD_PRIORITY"] = priority;
        }

        // LARP_SHADER_REPLACE names a folder ("0" was read as one and larp quit): "off" points it at an empty folder.
        string? emptyShaderReplace = null;
        if (opt["shader_replace"] == "off")
        {
            emptyShaderReplace = Path.Combine(binDirectory, "shader-replace-none");
            env["LARP_SHADER_REPLACE"] = emptyShaderReplace;
        }

        return new LarpOptionsEnvironment(env, emptyShaderReplace);
    }
}

/// <summary>
/// The <c>options.ini</c> → <c>LARP_*</c> translation of the LarpCity family, which is not larp-amd's: LarpCity's
/// <c>bin/launch.ps1</c> reads only <c>frame_rate</c> (30/40/60, <c>60</c> when left out), <c>stream_budget</c> (a CLI flag
/// LL already passes) and <c>fsr_fg_version</c>; LarpCity Neo's launcher adds <c>graphics_mode</c>, <c>preload_threads</c>,
/// <c>pipeline_misses</c> (NVIDIA package), and on its AMD package <c>heap_first_lane</c>, <c>coherent_views</c>,
/// <c>no_live_quads</c> and <c>cores</c>. A key the package's file does not name sets nothing, so one translation serves
/// every runtime of the family; without an <c>options.ini</c> (MiniXS) only the DLSS / FSR folders are passed.
/// </summary>
public static class LarpCityOptionsEnvironmentMapper
{
    public static LarpOptionsEnvironment Build(IniDocument? options, string binDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(binDirectory);

        Dictionary<string, string> env = new(StringComparer.Ordinal)
        {
            ["LARP_DLSS_PATH"] = Path.Combine(binDirectory, "dlss"),
            ["LARP_FSR_PATH"] = Path.Combine(binDirectory, "fsr")
        };

        if (options is null)
        {
            return new LarpOptionsEnvironment(env, null);
        }

        string? Value(string key) => options.GetValue(key)?.Trim().ToLowerInvariant() is { Length: > 0 } v ? v : null;

        // Neo tells its packages apart by BUILD.txt, else by fsr_fg_version, which only the AMD one ships.
        bool amdPackage = Value("fsr_fg_version") is not null;

        string frameRate = Value("frame_rate") ?? "60";
        if (frameRate != "default")
        {
            env["LARP_FRAME_RATE"] = frameRate;
        }

        if (Value("fsr_fg_version") is { } fgVersion && fgVersion != "default")
        {
            env["LARP_FSR_FG_VERSION"] = fgVersion;
        }

        string? preload = Value("preload_threads");
        if (preload == "high")
        {
            env["LARP_PRELOAD_THREADS"] = "high";
        }

        if (Value("graphics_mode") is { } mode && mode != "default")
        {
            // With a mode on, the values the file ships with count as not chosen (Neo's launcher).
            env["LARP_GRAPHICS_MODE"] = mode;
            if (frameRate == "60")
            {
                env.Remove("LARP_FRAME_RATE");
            }

            if (!amdPackage && preload == "high")
            {
                env.Remove("LARP_PRELOAD_THREADS");
            }
        }

        if (!amdPackage && Value("pipeline_misses") == "worker")
        {
            env["LARP_ASYNC_PIPELINES"] = "1";
        }

        if (amdPackage)
        {
            foreach ((string key, string variable, string on) in new[]
            {
                ("heap_first_lane", "LARP_HEAP_FIRST_LANE", "1"),
                ("coherent_views", "LARP_COHERENT_VIEWS", "1"),
                ("no_live_quads", "LARP_NO_LIVE_QUADS", "all")
            })
            {
                switch (Value(key))
                {
                    case "on":
                        env[variable] = on;
                        break;
                    case "off":
                        env[variable] = "0";
                        break;
                }
            }

            if (Value("cores") is { } cores && cores != "default")
            {
                env["LARP_CORES"] = cores;
            }
        }

        return new LarpOptionsEnvironment(env, null);
    }
}

/// <summary>Picks the <c>options.ini</c> translation of a runtime's family.</summary>
public static class RuntimeOptionsEnvironment
{
    /// <param name="family">The runtime's adapter family; larp-amd's when the runtime is not in the catalog.</param>
    public static LarpOptionsEnvironment Build(
        RuntimeAdapterFamily family,
        IniDocument? options,
        string binDirectory,
        bool xessAvailable,
        string? logsDirectory = null) => family switch
        {
            RuntimeAdapterFamily.LarpCity => LarpCityOptionsEnvironmentMapper.Build(options, binDirectory),
            // A catalog-only fork follows larp-amd's script when its package ships an options.ini; one that ships none
            // (VODKA) has no translation: only the DLSS / FSR folders.
            RuntimeAdapterFamily.GenericLarp when options is null => new LarpOptionsEnvironment(
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["LARP_DLSS_PATH"] = Path.Combine(binDirectory, "dlss"),
                    ["LARP_FSR_PATH"] = Path.Combine(binDirectory, "fsr")
                },
                null),
            _ => LarpOptionsEnvironmentMapper.Build(options, binDirectory, xessAvailable, logsDirectory)
        };
}

/// <summary>
/// How LL's profile values go into an installation's <c>options.ini</c> without breaking what the package shipped:
/// every other line stays, and only keys the file already declares are set, since a start script may stop at a key
/// it does not know (larp-amd's <c>launch2.ps1</c>: <c>not an option</c>). Without a file, only larp-amd (whose
/// keys LL writes) gets a new one; other runtimes get none, so nothing they never read starts being translated.
/// </summary>
public static class OptionsIniUpdate
{
    /// <returns>The keys set (empty: nothing to write).</returns>
    public static IReadOnlyList<string> Apply(
        IniDocument document,
        bool fileExists,
        RuntimeAdapterFamily family,
        IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(values);
        if (!fileExists && family != RuntimeAdapterFamily.LarpAmd)
        {
            return [];
        }

        List<string> set = [];
        foreach ((string key, string value) in values)
        {
            string? current = document.GetValue(key);
            if (fileExists && current is null)
            {
                continue; // a key this package does not know
            }

            if (!string.Equals(current?.Trim(), value, StringComparison.OrdinalIgnoreCase))
            {
                document.SetValue(key, value);
                set.Add(key);
            }
        }

        return set;
    }
}
