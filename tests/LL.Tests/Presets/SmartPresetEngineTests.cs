using LL.Core.Configuration;
using LL.Core.Hardware;
using LL.Core.Presets;
using Xunit;

namespace LL.Tests.Presets;

public sealed class SmartPresetEngineTests
{
    private readonly SmartPresetEngine _engine = new();

    [Fact]
    public void RecommendProfile_SixteenGbAmdRdna3_SelectsSeriesXAndMenuAntiLag2()
    {
        HardwareProfile hw = CreateHardware(GpuVendor.Amd, GpuArchitecture.AmdRdna3, 16_384);

        LaunchProfile profile = _engine.RecommendProfile(hw);

        Assert.Equal(ConsoleProfile.SeriesX, profile.Console);
        Assert.Null(profile.StreamBudgetMb);
        Assert.Equal(UpscalerMode.Fsr, profile.Upscaler);
        Assert.Equal(FrameGenerationMode.Xess2x, profile.FrameGeneration);
        Assert.Equal(LowLatencyMode.Menu, profile.LowLatency);
        Assert.Equal(ShaderWaveWidth.Default, profile.WaveWidth);
        Assert.Equal(ShaderCompileThreads.Max, profile.CompileThreads);
    }

    [Fact]
    public void RecommendProfile_EightGbAmdRdna2_SelectsSeriesS()
    {
        HardwareProfile hw = CreateHardware(GpuVendor.Amd, GpuArchitecture.AmdRdna2, 8_192);

        LaunchProfile profile = _engine.RecommendProfile(hw);

        Assert.Equal(ConsoleProfile.SeriesS, profile.Console);
        Assert.Null(profile.StreamBudgetMb);
    }

    [Fact]
    public void RecommendProfile_NvidiaRtx40_SelectsDlssAndDlssG()
    {
        HardwareProfile hw = CreateHardware(GpuVendor.Nvidia, GpuArchitecture.NvidiaRtx40, 12_288);

        LaunchProfile profile = _engine.RecommendProfile(hw);

        Assert.Equal(ConsoleProfile.SeriesX, profile.Console);
        Assert.Equal(UpscalerMode.Dlss, profile.Upscaler);
        Assert.Equal(FrameGenerationMode.DlssG, profile.FrameGeneration);
        Assert.Equal(LowLatencyMode.On, profile.LowLatency);
    }

    [Fact]
    public void RecommendProfile_IntelArc_SelectsXessUpscaler()
    {
        HardwareProfile hw = CreateHardware(GpuVendor.Intel, GpuArchitecture.IntelArc, 8_192);

        LaunchProfile profile = _engine.RecommendProfile(hw);

        Assert.Equal(UpscalerMode.Xess, profile.Upscaler);
        Assert.Equal(FrameGenerationMode.Xess2x, profile.FrameGeneration);
        Assert.Equal(LowLatencyMode.Off, profile.LowLatency);
    }

    [Fact]
    public void EvaluatePreflight_MissingPathsUnsupportedGpuAndLowRam_ReportsAllIssues()
    {
        HardwareProfile hw = CreateHardware(
            GpuVendor.Amd,
            GpuArchitecture.AmdRdna1OrOlder,
            8_192,
            ramMb: 8_192,
            pageFileMb: 1_024,
            supportsMeshShaders: false,
            os: HostOs.Linux);

        PreflightReport report = _engine.EvaluatePreflight(hw, hasValidGameDirectory: false, hasInstalledRuntime: false);

        Assert.False(report.CanLaunch);
        Assert.True(report.HasWarnings);
        Assert.Contains(report.Issues, static i => i.Code == "preflight.game_dir_missing" && i.Severity == PreflightSeverity.Error);
        Assert.Contains(report.Issues, static i => i.Code == "preflight.runtime_missing" && i.Severity == PreflightSeverity.Error);
        Assert.Contains(report.Issues, static i => i.Code == "preflight.unsupported_gpu" && i.Severity == PreflightSeverity.Error);
        Assert.Contains(report.Issues, static i => i.Code == "preflight.low_memory_headroom" && i.Severity == PreflightSeverity.Warning);
        Assert.Contains(report.Issues, static i => i.Code == "preflight.non_windows_host" && i.Severity == PreflightSeverity.Info);
    }

    [Fact]
    public void EvaluatePreflight_HealthyWindowsSystem_CanLaunchWithoutWarnings()
    {
        HardwareProfile hw = CreateHardware(GpuVendor.Amd, GpuArchitecture.AmdRdna3, 16_384, ramMb: 32_768, pageFileMb: 16_384);

        PreflightReport report = _engine.EvaluatePreflight(hw, hasValidGameDirectory: true, hasInstalledRuntime: true);

        Assert.True(report.CanLaunch);
        Assert.False(report.HasWarnings);
        Assert.Empty(report.Issues);
    }

    private static HardwareProfile CreateHardware(
        GpuVendor vendor,
        GpuArchitecture architecture,
        int vramMb,
        int ramMb = 32_768,
        int pageFileMb = 16_384,
        bool supportsMeshShaders = true,
        HostOs os = HostOs.Windows) =>
        new(
            os,
            "AMD Ryzen 7 5800X3D",
            16,
            ramMb,
            pageFileMb,
            "Test GPU",
            vendor,
            architecture,
            vramMb,
            "24.12.1",
            "0x747E",
            supportsMeshShaders);
}
