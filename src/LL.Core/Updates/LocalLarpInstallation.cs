using LL.Core.Configuration;

namespace LL.Core.Updates;

/// <summary>
/// Represents either a launcher-managed runtime under <c>runtimes/larp/&lt;tag&gt;/</c>
/// or an existing local installation selected by the user (e.g., <c>larp-amd-fix-4.2</c>).
/// </summary>
public sealed record LocalLarpInstallation(
    string Id,
    string DisplayName,
    string RootPath,
    string ExecutablePath,
    string DataDirectoryPath,
    string OptionsIniPath,
    bool IsManaged,
    string? DetectedBuildInfo = null,
    string? DetectedGameDirectory = null,
    ConsoleProfile? DetectedConsoleProfile = null);

/// <summary>
/// A previously known installation whose folder or <c>larp.exe</c> no longer exists on disk
/// and was removed from LL's listing (the files themselves are never touched).
/// </summary>
public sealed record MissingLarpInstallation(
    string Id,
    string DisplayName,
    string RootPath,
    bool IsManaged,
    MissingInstallationReason Reason = MissingInstallationReason.NotFound);

public enum MissingInstallationReason
{
    /// <summary>The folder (or its <c>larp.exe</c>) no longer exists.</summary>
    NotFound = 0,

    /// <summary>The folder exists but is not a complete larp package (e.g. the <c>bin\</c> subfolder was registered).</summary>
    InvalidPackage = 1
}
