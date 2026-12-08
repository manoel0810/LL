using System.Globalization;

namespace LL.Core.Diagnostics;

/// <summary>
/// Analyzes <c>larp.exe</c> exit codes and crash logs to suggest safe, targeted fixes.
/// </summary>
public interface ICrashAdvisor
{
    public CrashAdvice Analyze(int exitCode, string? logExcerpt = null);
}

/// <summary>
/// Deterministic crash analyzer grounded in <c>iceboerg00/larp-amd</c> troubleshooting guidance.
/// </summary>
public sealed class CrashAdvisor : ICrashAdvisor
{
    private const int ExitDeviceRemoved = -2005270523; // 0x887A0006
    private const int ExitAccessViolation = -1073741819; // 0xC0000005
    private const int ExitBreakpointOrAudio = -2147483645; // 0x80000003

    public CrashAdvice Analyze(int exitCode, string? logExcerpt = null)
    {
        string log = logExcerpt ?? string.Empty;
        Dictionary<string, string> parameters = new(StringComparer.Ordinal)
        {
            ["exitCode"] = exitCode.ToString(CultureInfo.InvariantCulture)
        };

        if (log.Contains("memory allocation of", StringComparison.OrdinalIgnoreCase) &&
            log.Contains("bytes failed", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashAdvice(
                "crash.out_of_memory",
                "crash.out_of_memory",
                parameters,
                RecommendedFixAction.EnableSystemManagedPageFile);
        }

        if (exitCode == ExitDeviceRemoved ||
            log.Contains("0x887A0006", StringComparison.OrdinalIgnoreCase) ||
            log.Contains("DXGI_ERROR_DEVICE_REMOVED", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashAdvice(
                "crash.device_removed",
                "crash.device_removed",
                parameters,
                RecommendedFixAction.EnableGpuCrashData);
        }

        if (exitCode == ExitAccessViolation ||
            log.Contains("amdxc64.dll", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashAdvice(
                "crash.amd_shader_compiler",
                "crash.amd_shader_compiler",
                parameters,
                RecommendedFixAction.UpdateLarpOrSetWaveLanes32);
        }

        if (exitCode == ExitBreakpointOrAudio)
        {
            return new CrashAdvice(
                "crash.sound_init_or_breakpoint",
                "crash.sound_init_or_breakpoint",
                parameters,
                RecommendedFixAction.BundleSanitizedLogs);
        }

        return new CrashAdvice(
            "crash.unknown_exit",
            "crash.unknown_exit",
            parameters,
            RecommendedFixAction.BundleSanitizedLogs);
    }
}
