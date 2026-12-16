using LL.Core.Runtimes;

namespace LL.Infrastructure.System;

/// <summary>
/// Resolves all persistent and versioned directories used by LL without hardcoding OS paths.
/// </summary>
public sealed record WorkspacePaths(string AppBaseDirectory, string WorkspaceDirectory)
{
    public string BundledLocalesDirectory => Path.Combine(AppBaseDirectory, "locales");

    public string UserLocalesDirectory => Path.Combine(WorkspaceDirectory, "locales");

    public string BundledRuntimeCatalogDirectory => Path.Combine(AppBaseDirectory, "runtimes-catalog");

    public string RemoteRuntimeCatalogDirectory => Path.Combine(WorkspaceDirectory, "runtimes-catalog-remote");

    public string UserRuntimeCatalogDirectory => Path.Combine(WorkspaceDirectory, "runtimes-catalog");

    public string BundledGameIntegrityManifestFilePath => Path.Combine(AppBaseDirectory, "game-integrity-manifest.json");

    public string UserGameIntegrityManifestFilePath => Path.Combine(WorkspaceDirectory, "game-integrity-manifest.json");

    /// <summary><c>runtimes/</c>: legacy installations in <c>larp/</c>, new ones in <c>&lt;runtime&gt;/[&lt;channel&gt;/]&lt;tag&gt;/</c>.</summary>
    public string RuntimesRootDirectory => Path.Combine(WorkspaceDirectory, "runtimes");

    /// <summary>Legacy (pre-multi-runtime) managed installations: <c>runtimes/larp/&lt;tag&gt;/</c>, all <c>larp-amd</c>.</summary>
    public string RuntimesDirectory => Path.Combine(RuntimesRootDirectory, ManagedInstallationIds.LegacyFolder);

    /// <summary>Shader caches of managed installations, one folder per runtime so runtimes never invalidate each other.</summary>
    public string CacheRootDirectory => Path.Combine(WorkspaceDirectory, "cache");

    /// <summary>The legacy shared cache, still used by <c>larp-amd</c> while it exists (moving it would force a full recompile).</summary>
    public string LegacyCacheDirectory => Path.Combine(DataDirectory, "cache");

    public string DataDirectory => Path.Combine(WorkspaceDirectory, "data");

    /// <summary>
    /// <c>config/</c>: each installation's own configuration files (runtime + version), since every runtime and version
    /// may write and read them its own way. The saves stay shared in <see cref="DataDirectory"/>.
    /// </summary>
    public string ConfigRootDirectory => Path.Combine(WorkspaceDirectory, "config");

    /// <summary>The shared title files found before configuration was kept per installation, kept once as they were.</summary>
    public string ConfigBeforeIsolationDirectory => Path.Combine(ConfigRootDirectory, "_before-isolation");

    /// <summary>
    /// Configuration folder of an installation: a managed one mirrors its folder under <c>runtimes/</c>
    /// (<c>config/larp-amd/amd-4.7/</c>, legacy <c>config/larp/&lt;tag&gt;/</c>); a local folder gets
    /// <c>config/local/&lt;folder&gt;-&lt;hash of its path&gt;/</c>.
    /// </summary>
    public string GetInstallationConfigDirectory(string installationRoot, bool isManaged)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installationRoot);
        string root = Path.GetFullPath(installationRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (isManaged)
        {
            string relative = Path.GetRelativePath(Path.GetFullPath(RuntimesRootDirectory), root);
            if (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative) && relative != ".")
            {
                return Path.Combine([ConfigRootDirectory, .. relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Select(SanitizeSegment)]);
            }
        }

        byte[] hash = global::System.Security.Cryptography.SHA256.HashData(global::System.Text.Encoding.UTF8.GetBytes(root.ToUpperInvariant()));
        string name = SanitizeSegment(Path.GetFileName(root));
        return Path.Combine(ConfigRootDirectory, "local", $"{name}-{Convert.ToHexString(hash, 0, 4).ToLowerInvariant()}");
    }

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

    /// <summary>
    /// Folder of a managed installation id: a bare tag is legacy (<c>runtimes/larp/&lt;tag&gt;/</c>); a new-layout id maps
    /// to its segments under <c>runtimes/</c>. <see langword="null"/> for ids that are neither (e.g. path traversal).
    /// </summary>
    public string? GetManagedInstallationDirectory(string? installationId)
    {
        if (string.IsNullOrWhiteSpace(installationId))
        {
            return null;
        }

        if (ManagedInstallationIds.TryGetSegments(installationId, out IReadOnlyList<string> segments))
        {
            return Path.Combine([RuntimesRootDirectory, .. segments]);
        }

        return installationId.Contains('/', StringComparison.Ordinal) || installationId.Contains('\\', StringComparison.Ordinal)
            ? null
            : GetRuntimeDirectory(installationId);
    }

    /// <summary>
    /// Cache folder for a managed installation of <paramref name="runtimeId"/>: <c>cache/&lt;runtime&gt;/</c>, except that
    /// <c>larp-amd</c> keeps using the legacy <c>data/cache</c> while it exists.
    /// </summary>
    public string GetRuntimeCacheDirectory(string runtimeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeId);
        if (string.Equals(runtimeId, RuntimeIds.LarpAmd, StringComparison.OrdinalIgnoreCase) && Directory.Exists(LegacyCacheDirectory))
        {
            return LegacyCacheDirectory;
        }

        return Path.Combine(CacheRootDirectory, ManagedInstallationIds.ToSegment(runtimeId));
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
