using LL.Core.Configuration;
using LL.Core.Runtimes;

namespace LL.Core.Updates;

/// <summary>
/// Represents either a launcher-managed runtime under <c>runtimes/larp/&lt;tag&gt;/</c>
/// or an existing local installation selected by the user (e.g., <c>larp-amd-fix-4.2</c>).
/// <see cref="RuntimeId"/>, <see cref="ChannelId"/> and <see cref="InstallMode"/> say which catalog runtime and
/// channel it is; installs from before multi-runtime support are <c>larp-amd</c> full installs.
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
    ConsoleProfile? DetectedConsoleProfile = null,
    string RuntimeId = RuntimeIds.LarpAmd,
    string? ChannelId = null,
    RuntimeInstallMode InstallMode = RuntimeInstallMode.Full);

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

/// <summary>Saves of a local folder copied once into the shared <c>data/</c> (the folder itself is left as it was).</summary>
public sealed record AdoptedLocalSaves(string SourceDataDirectory, string FolderName, int FileCount);

/// <summary>
/// Disk space of an installation: the runtime itself and the shader cache it plays with. Installations LL manages share
/// one cache per runtime (<c>cache/&lt;runtime&gt;/</c>, <see cref="IsShaderCacheShared"/>); a local folder keeps its own
/// <c>cache/</c> inside it, which <see cref="ProgramBytes"/> then leaves out.
/// </summary>
public sealed record InstallationDiskUsage(long ProgramBytes, long ShaderCacheBytes, bool IsShaderCacheShared);
