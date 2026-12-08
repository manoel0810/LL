namespace LL.Infrastructure.System;

/// <summary>
/// Resolves all persistent and versioned directories used by LL without hardcoding OS paths.
/// </summary>
public sealed record WorkspacePaths(string AppBaseDirectory, string WorkspaceDirectory)
{
    public string BundledLocalesDirectory => Path.Combine(AppBaseDirectory, "locales");

    public string UserLocalesDirectory => Path.Combine(WorkspaceDirectory, "locales");

    public string RuntimesDirectory => Path.Combine(WorkspaceDirectory, "runtimes", "larp");

    public string DataDirectory => Path.Combine(WorkspaceDirectory, "data");

    public string LogsDirectory => Path.Combine(WorkspaceDirectory, "logs");

    public string SaveBackupsDirectory => Path.Combine(WorkspaceDirectory, "backups", "saves");

    public string StagingDirectory => Path.Combine(WorkspaceDirectory, "staging");

    public string ActiveRuntimeFilePath => Path.Combine(WorkspaceDirectory, "active-runtime.json");

    public string ExternalRuntimesFilePath => Path.Combine(WorkspaceDirectory, "external-runtimes.json");

    public string LibraryFilePath => Path.Combine(WorkspaceDirectory, "library.json");

    public string UserSettingsFilePath => Path.Combine(WorkspaceDirectory, "launcher-settings.json");

    public string SelfUpdateStagingDirectory => Path.Combine(StagingDirectory, "self-update");

    public string GetRuntimeDirectory(string tagName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tagName);
        string safeTag = SanitizeSegment(tagName);
        return Path.Combine(RuntimesDirectory, safeTag);
    }

    public static WorkspacePaths CreateDefault()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string workspaceRoot = string.IsNullOrWhiteSpace(localAppData)
            ? Path.Combine(AppContext.BaseDirectory, "workspace")
            : Path.Combine(localAppData, "LL");

        return new WorkspacePaths(AppContext.BaseDirectory, workspaceRoot);
    }

    private static string SanitizeSegment(string raw)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        char[] chars = raw.Trim().ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (Array.IndexOf(invalid, chars[i]) >= 0 || chars[i] == '/' || chars[i] == '\\')
            {
                chars[i] = '_';
            }
        }

        string sanitized = new(chars);
        return sanitized is "." or ".." ? "_" : sanitized;
    }
}
