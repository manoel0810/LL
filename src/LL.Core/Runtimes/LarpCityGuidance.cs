using System.Globalization;
using LL.Core.Configuration;
using LL.Core.Diagnostics;
using LL.Core.Hardware;
using LL.Core.Presets;

namespace LL.Core.Runtimes;

/// <summary>
/// Presets and crash advice from LarpCity's own guides (<c>docs/setup-and-quickstart.md</c> VRAM table and
/// <c>docs/troubleshooting-and-crashes.md</c> exit codes), which differ from <c>larp-amd</c>'s.
/// </summary>
public static class LarpCityGuidance
{
    private const int SeriesXVramThresholdMb = 16_384; // LarpCity recommends series-s.cmd up to 12 GB cards
    private const int ExitDeviceRemoved = -2005270523; // 0x887A0005
    private const int ExitDeviceHung = -2005270522; // 0x887A0006
    private const int ExitAccessViolation = -1073741819; // 0xC0000005
    private const int ExitAbort = -1073740791; // 0xC0000409
    private const int ExitBreakpoint = -2147483645; // 0x80000003
    private const int ExitNoRayTracing = 78; // larp's own stop: "host device: unsupported GPU"

    public static LaunchProfile RecommendProfile(HardwareProfile hardware, LaunchProfile? baseline = null)
    {
        ArgumentNullException.ThrowIfNull(hardware);

        LaunchProfile recommended = new SmartPresetEngine().RecommendProfile(hardware, baseline);
        bool nvidiaRtx = hardware.GpuVendor == GpuVendor.Nvidia && hardware.GpuArchitecture >= GpuArchitecture.NvidiaRtx20;

        return recommended with
        {
            Console = hardware.VramMb >= SeriesXVramThresholdMb ? ConsoleProfile.SeriesX : ConsoleProfile.SeriesS,
            // DLSS where ready, else FSR: LarpCity has no XeSS upscaler.
            Upscaler = nvidiaRtx ? UpscalerMode.Dlss : UpscalerMode.Fsr,
            Reflex = hardware.GpuVendor == GpuVendor.Nvidia ? ReflexMode.On : null,
            // Unset, the light bar follows the title.
            DualSenseLightbar = "auto"
        };
    }

    public static CrashAdvice AnalyzeCrash(int exitCode, string? logExcerpt = null)
    {
        string log = logExcerpt ?? string.Empty;
        Dictionary<string, string> parameters = new(StringComparer.Ordinal)
        {
            ["exitCode"] = exitCode.ToString(CultureInfo.InvariantCulture)
        };

        CrashAdvice Advice(string key, RecommendedFixAction action) => new(key, key, parameters, action);

        if (exitCode == ExitNoRayTracing || log.Contains("host device: unsupported GPU", StringComparison.OrdinalIgnoreCase))
        {
            return Advice("crash.larpcity_no_raytracing", RecommendedFixAction.None);
        }

        if (exitCode is ExitDeviceRemoved or ExitDeviceHung ||
            log.Contains("0x887A0005", StringComparison.OrdinalIgnoreCase) ||
            log.Contains("0x887A0006", StringComparison.OrdinalIgnoreCase) ||
            log.Contains("DXGI_ERROR_DEVICE_REMOVED", StringComparison.OrdinalIgnoreCase))
        {
            return Advice("crash.larpcity_device_removed", RecommendedFixAction.RaiseNvidiaShaderHeap);
        }

        if (log.Contains("no host copy", StringComparison.OrdinalIgnoreCase) || exitCode == ExitAbort)
        {
            return Advice("crash.larpcity_no_host_copy", RecommendedFixAction.ForceHighPerformanceGpu);
        }

        if (exitCode == ExitAccessViolation || log.Contains("amdxc64.dll", StringComparison.OrdinalIgnoreCase))
        {
            return Advice("crash.larpcity_amd_shader_compiler", RecommendedFixAction.UpdateRuntime);
        }

        if (exitCode == ExitBreakpoint)
        {
            return Advice("crash.larpcity_breakpoint", RecommendedFixAction.CheckGameFiles);
        }

        // Generic cases (out of memory, unknown exit) read the same for every runtime.
        return new CrashAdvisor().Analyze(exitCode, logExcerpt);
    }
}
