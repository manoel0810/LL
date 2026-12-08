namespace LL.Core.Presets;

public enum PreflightSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2
}

/// <summary>
/// A localized preflight check finding using a translation key and named placeholders.
/// </summary>
public sealed record PreflightIssue(
    string Code,
    PreflightSeverity Severity,
    string LocalizationKey,
    IReadOnlyDictionary<string, string> Parameters);

/// <summary>
/// Aggregated preflight report before launching <c>larp.exe</c>.
/// </summary>
public sealed record PreflightReport(IReadOnlyList<PreflightIssue> Issues)
{
    public bool CanLaunch => !Issues.Any(static i => i.Severity == PreflightSeverity.Error);

    public bool HasWarnings => Issues.Any(static i => i.Severity == PreflightSeverity.Warning);
}
