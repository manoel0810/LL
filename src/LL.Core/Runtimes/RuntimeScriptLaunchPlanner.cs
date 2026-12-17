namespace LL.Core.Runtimes;

/// <summary>The folders a package's start script is given (<see cref="RuntimeLaunchScript"/> tokens).</summary>
public sealed record RuntimeScriptFolders(
    string InstallDirectory,
    string GameDirectory,
    string DataDirectory,
    string CacheDirectory,
    string LogsDirectory);

/// <summary>The PowerShell command line that runs a package's own start script.</summary>
public static class RuntimeScriptLaunchPlanner
{
    /// <summary>
    /// <c>-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File &lt;script&gt;</c> and the manifest's
    /// arguments, each token replaced by its folder (without a trailing separator, which would end a quoted
    /// argument with an escaped quote).
    /// </summary>
    public static IReadOnlyList<string> BuildArguments(RuntimeLaunchScript launch, string scriptPath, RuntimeScriptFolders folders)
    {
        ArgumentNullException.ThrowIfNull(launch);
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptPath);
        ArgumentNullException.ThrowIfNull(folders);

        List<string> arguments = ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath];
        foreach (string argument in launch.Arguments)
        {
            arguments.Add(argument switch
            {
                RuntimeLaunchScript.GameDirectoryToken => Trim(folders.GameDirectory),
                RuntimeLaunchScript.DataDirectoryToken => Trim(folders.DataDirectory),
                RuntimeLaunchScript.CacheDirectoryToken => Trim(folders.CacheDirectory),
                RuntimeLaunchScript.LogsDirectoryToken => Trim(folders.LogsDirectory),
                RuntimeLaunchScript.InstallDirectoryToken => Trim(folders.InstallDirectory),
                _ => argument
            });
        }

        return arguments;
    }

    private static string Trim(string path)
    {
        string trimmed = path.TrimEnd('/', '\\');
        // A drive root ("C:\") keeps its separator: "C:" alone means the drive's current folder.
        return trimmed.Length == 2 && trimmed[1] == ':' ? path : trimmed;
    }
}
