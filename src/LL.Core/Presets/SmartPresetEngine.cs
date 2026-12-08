using System.Globalization;
using LL.Core.Configuration;
using LL.Core.Hardware;

namespace LL.Core.Presets;

/// <summary>
/// Computes hardware-aware <see cref="LaunchProfile"/> defaults and preflight health checks.
/// </summary>
public interface ISmartPresetEngine
{
    public LaunchProfile RecommendProfile(HardwareProfile hardware, LaunchProfile? baseline = null);

    public PreflightReport EvaluatePreflight(
        HardwareProfile hardware,
        bool hasValidGameDirectory,
        bool hasInstalledRuntime);
}

/// <summary>
/// Deterministic preset engine grounded in <c>iceboerg00/larp-amd</c> hardware constraints.
/// </summary>
public sealed class SmartPresetEngine : ISmartPresetEngine
{
    private const int SeriesXVramThresholdMb = 12_288;
    private const int MinimumCommitHeadroomMb = 11_264; // ~11 GB required by larp

    public LaunchProfile RecommendProfile(HardwareProfile hardware, LaunchProfile? baseline = null)
    {
        ArgumentNullException.ThrowIfNull(hardware);

        LaunchProfile template = baseline ?? LaunchProfile.Default;
        ConsoleProfile console = hardware.VramMb >= SeriesXVramThresholdMb
            ? ConsoleProfile.SeriesX
            : ConsoleProfile.SeriesS;

        FrameGenerationMode frameGen = hardware.GpuVendor switch
        {
            GpuVendor.Nvidia when hardware.GpuArchitecture is GpuArchitecture.NvidiaRtx40 or GpuArchitecture.NvidiaRtx50
                => FrameGenerationMode.DlssG,
            _ => FrameGenerationMode.Xess2x
        };

        UpscalerMode upscaler = hardware.GpuVendor switch
        {
            GpuVendor.Nvidia when hardware.GpuArchitecture >= GpuArchitecture.NvidiaRtx20 => UpscalerMode.Dlss,
            GpuVendor.Intel => UpscalerMode.Xess,
            _ => UpscalerMode.Fsr
        };

        LowLatencyMode lowLatency = hardware.GpuVendor switch
        {
            GpuVendor.Amd => LowLatencyMode.Menu,
            GpuVendor.Nvidia => LowLatencyMode.On,
            _ => LowLatencyMode.Off
        };

        return template with
        {
            Console = console,
            StreamBudgetMb = null, // Let larp-amd 4.6+ manage dynamic 1/3 VRAM budget on <= 8 GB cards
            Upscaler = upscaler,
            FrameGeneration = frameGen,
            FrameGenPacing = FrameGenPacingMode.Auto,
            FgHudless = true,
            LowLatency = lowLatency,
            WaveWidth = ShaderWaveWidth.Default,
            CompileThreads = ShaderCompileThreads.Max,
            AmdLeaveOut = "default",
            AmdGlassPrepass = false
        };
    }

    public PreflightReport EvaluatePreflight(
        HardwareProfile hardware,
        bool hasValidGameDirectory,
        bool hasInstalledRuntime)
    {
        ArgumentNullException.ThrowIfNull(hardware);

        List<PreflightIssue> issues = [];

        if (!hasValidGameDirectory)
        {
            issues.Add(new PreflightIssue(
                "preflight.game_dir_missing",
                PreflightSeverity.Error,
                "preflight.game_dir_missing",
                new Dictionary<string, string>()));
        }

        if (!hasInstalledRuntime)
        {
            issues.Add(new PreflightIssue(
                "preflight.runtime_missing",
                PreflightSeverity.Error,
                "preflight.runtime_missing",
                new Dictionary<string, string>()));
        }

        if (!hardware.SupportsMeshShaders ||
            hardware.GpuArchitecture is GpuArchitecture.AmdRdna1OrOlder or GpuArchitecture.NvidiaGtx10OrOlder)
        {
            issues.Add(new PreflightIssue(
                "preflight.unsupported_gpu",
                PreflightSeverity.Error,
                "preflight.unsupported_gpu",
                new Dictionary<string, string>
                {
                    ["gpuName"] = hardware.GpuName,
                    ["architecture"] = hardware.GpuArchitecture.ToString()
                }));
        }

        if (hardware.TotalCommitHeadroomMb > 0 && hardware.TotalCommitHeadroomMb < MinimumCommitHeadroomMb)
        {
            issues.Add(new PreflightIssue(
                "preflight.low_memory_headroom",
                PreflightSeverity.Warning,
                "preflight.low_memory_headroom",
                new Dictionary<string, string>
                {
                    ["totalGb"] = hardware.TotalCommitHeadroomGb.ToString("0.0", CultureInfo.InvariantCulture)
                }));
        }

        if (hardware.Os is HostOs.MacOs or HostOs.Linux)
        {
            issues.Add(new PreflightIssue(
                "preflight.non_windows_host",
                PreflightSeverity.Info,
                "preflight.non_windows_host",
                new Dictionary<string, string>
                {
                    ["osName"] = hardware.Os.ToString()
                }));
        }

        return new PreflightReport(issues);
    }
}
