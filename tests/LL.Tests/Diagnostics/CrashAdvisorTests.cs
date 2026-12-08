using LL.Core.Diagnostics;
using Xunit;

namespace LL.Tests.Diagnostics;

public sealed class CrashAdvisorTests
{
    private readonly CrashAdvisor _advisor = new();

    [Fact]
    public void Analyze_OutOfMemoryLog_SuggestsSystemManagedPageFile()
    {
        CrashAdvice advice = _advisor.Analyze(1, "fatal: memory allocation of 4096 bytes failed");

        Assert.Equal("crash.out_of_memory", advice.Code);
        Assert.Equal(RecommendedFixAction.EnableSystemManagedPageFile, advice.RecommendedAction);
    }

    [Fact]
    public void Analyze_DeviceRemovedExitCode_SuggestsEnableGpuCrashData()
    {
        CrashAdvice advice = _advisor.Analyze(-2005270523);

        Assert.Equal("crash.device_removed", advice.Code);
        Assert.Equal("-2005270523", advice.Parameters["exitCode"]);
        Assert.Equal(RecommendedFixAction.EnableGpuCrashData, advice.RecommendedAction);
    }

    [Fact]
    public void Analyze_AmdShaderCompilerExitCode_SuggestsUpdateOrWaveLanes32()
    {
        CrashAdvice advice = _advisor.Analyze(-1073741819, "faulting module: amdxc64.dll");

        Assert.Equal("crash.amd_shader_compiler", advice.Code);
        Assert.Equal(RecommendedFixAction.UpdateLarpOrSetWaveLanes32, advice.RecommendedAction);
    }

    [Fact]
    public void Analyze_BreakpointAudioExitCode_ReturnsSoundInitAdvice()
    {
        CrashAdvice advice = _advisor.Analyze(-2147483645);

        Assert.Equal("crash.sound_init_or_breakpoint", advice.Code);
        Assert.Equal(RecommendedFixAction.BundleSanitizedLogs, advice.RecommendedAction);
    }

    [Fact]
    public void Analyze_UnknownExitCode_ReturnsGenericUnknownAdvice()
    {
        CrashAdvice advice = _advisor.Analyze(42);

        Assert.Equal("crash.unknown_exit", advice.Code);
        Assert.Equal("42", advice.Parameters["exitCode"]);
        Assert.Equal(RecommendedFixAction.BundleSanitizedLogs, advice.RecommendedAction);
    }
}
