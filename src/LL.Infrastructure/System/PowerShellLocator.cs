using LL.Core.Runtimes;

namespace LL.Infrastructure.System;

/// <summary>
/// Finds the PowerShell a package's start script needs: Windows PowerShell 5.1 ships with Windows; PowerShell 7
/// (<c>pwsh.exe</c>) is installed by the user (winget, MSI, Microsoft Store), so it is looked for on <c>PATH</c> and in
/// the folders those installers use.
/// </summary>
public static class PowerShellLocator
{
    public const string PwshFileName = "pwsh.exe";

    public static string? Find(RuntimeScriptShell shell) =>
        Find(shell, Environment.GetEnvironmentVariable, File.Exists, Environment.SystemDirectory);

    public static string? Find(
        RuntimeScriptShell shell,
        Func<string, string?> environment,
        Func<string, bool> fileExists,
        string systemDirectory)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(fileExists);

        if (shell == RuntimeScriptShell.WindowsPowerShell)
        {
            string windowsPowerShell = Path.Combine(systemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            return fileExists(windowsPowerShell) ? windowsPowerShell : null;
        }

        List<string> candidates = [];
        foreach (string directory in (environment("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // Only absolute PATH entries: a relative one would resolve against LL's own working folder.
            string unquoted = directory.Trim('"');
            if (Path.IsPathFullyQualified(unquoted))
            {
                candidates.Add(Path.Combine(unquoted, PwshFileName));
            }
        }

        foreach (string variable in (string[])["ProgramFiles", "ProgramW6432"])
        {
            if (environment(variable) is { Length: > 0 } programFiles)
            {
                candidates.Add(Path.Combine(programFiles, "PowerShell", "7", PwshFileName));
            }
        }

        if (environment("LOCALAPPDATA") is { Length: > 0 } localAppData)
        {
            candidates.Add(Path.Combine(localAppData, "Microsoft", "WindowsApps", PwshFileName));
        }

        return candidates.FirstOrDefault(fileExists);
    }
}
