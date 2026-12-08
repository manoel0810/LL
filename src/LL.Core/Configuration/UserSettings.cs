namespace LL.Core.Configuration;

public enum ThemeModePreference
{
    System = 0,
    Dark = 1,
    Light = 2
}

/// <summary>
/// Persistent launcher preferences and profile stored across sessions.
/// </summary>
public sealed record UserSettings
{
    public ThemeModePreference Theme { get; init; } = ThemeModePreference.Dark;

    public string LocaleCode { get; init; } = "pt-BR";

    public string GameExecutablePath { get; init; } = string.Empty;

    public string CompatibilityWrapperPath { get; init; } = string.Empty;

    public bool SidebarCollapsed { get; init; }

    public LaunchProfile Profile { get; init; } = LaunchProfile.Default;

    public static UserSettings Default => new();
}
