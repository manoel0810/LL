namespace LL.Core.Diagnostics;

public enum RecommendedFixAction
{
    None = 0,
    EnableGpuCrashData = 1,
    UpdateLarpOrSetWaveLanes32 = 2,
    EnableSystemManagedPageFile = 3,
    SwitchToSeriesSOrDefaultBudget = 4,
    BundleSanitizedLogs = 5,
    RaiseNvidiaShaderHeap = 6,
    ForceHighPerformanceGpu = 7,
    CheckGameFiles = 8,
    UpdateRuntime = 9
}

/// <summary>
/// Actionable localized diagnosis derived from process exit codes and crash logs.
/// </summary>
public sealed record CrashAdvice(
    string Code,
    string LocalizationKey,
    IReadOnlyDictionary<string, string> Parameters,
    RecommendedFixAction RecommendedAction);
