using System.Text.Json;
using LL.Core.Configuration;

namespace LL.Core.Runtimes;

/// <summary>
/// Configuration kept per installation (runtime + version): every runtime, and every version of one, may write and
/// read its configuration files its own way, so one never edits another's. The saves stay shared.
/// <para>
/// <c>options.ini</c>, <c>controls.ini</c> and <c>launcher.ini</c> of a downloaded runtime live in its own
/// configuration folder (a local folder keeps its own, as its package does). The title files larp keeps in the data
/// folder (<see cref="TitleFiles"/>) cannot be moved, since larp reads them only below <c>LARP_DATA_DIR</c> beside the
/// saves: the installation's copy is put there before each session and taken back after it. A marker beside them
/// records whose copy is there and how it looked when it was put there or last taken back, so a session that never
/// gave its copy back (LL closed while the game ran) is still taken back before the next one, and an edit made in LL
/// since is never overwritten by an unchanged file.
/// </para>
/// </summary>
public static class RuntimeConfigIsolation
{
    /// <summary>Title files below the data folder that belong to the installation that runs.</summary>
    public static IReadOnlyList<string> TitleFiles { get; } = [RuntimeOptionFiles.SettingsRelativePath, RuntimeOptionFiles.GameValuesRelativePath];

    /// <summary>Files a downloaded runtime keeps in its configuration folder (a local folder keeps them itself).</summary>
    public static IReadOnlyList<string> OptionFiles { get; } = ["options.ini", RuntimeOptionFiles.ControlsFileName, RuntimeOptionFiles.LauncherFileName];

    /// <summary>In the data folder: whose title files are there.</summary>
    public const string OwnerFileName = ".ll-config-owner.json";

    /// <summary>In each configuration folder: which installation and runtime it belongs to.</summary>
    public const string InstallationFileName = "installation.json";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>Whether a title file changed since it was put in place or last taken back (a file that is gone counts as unchanged).</summary>
    public static bool NeedsTakingBack(string? recordedHash, string? currentHash) =>
        currentHash is not null && !string.Equals(recordedHash, currentHash, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The first <c>options.ini</c> of an installation: the package's own file (its runtime's keys and comments), with
    /// the values of the once-shared <c>data/options.ini</c> for the keys the package declares. A key the package does
    /// not know (another runtime's) is left out; an unreadable file leaves the package's text as it is.
    /// </summary>
    public static string SeedOptions(string packageText, string? sharedText)
    {
        ArgumentNullException.ThrowIfNull(packageText);
        if (string.IsNullOrWhiteSpace(sharedText) ||
            IniParser.Parse(packageText) is not { IsSuccess: true } package ||
            IniParser.Parse(sharedText) is not { IsSuccess: true } shared)
        {
            return packageText;
        }

        bool changed = false;
        foreach ((string key, string value) in shared.Value.ToDictionary())
        {
            if (package.Value.GetValue(key) is { } current && !string.Equals(current.Trim(), value.Trim(), StringComparison.Ordinal))
            {
                package.Value.SetValue(key, value.Trim());
                changed = true;
            }
        }

        return changed ? IniParser.Serialize(package.Value) : packageText;
    }

    /// <summary>
    /// Whether a downloaded runtime takes the once-shared <paramref name="file"/> of <c>data/</c> when its package ships
    /// none: <c>controls.ini</c> (every larp reads the same keys) for any runtime; <c>options.ini</c> and
    /// <c>launcher.ini</c> (larp-amd's own keys) only for larp-amd, whose installations all used them before.
    /// </summary>
    public static bool TakesSharedFile(string runtimeId, string file) =>
        string.Equals(file, RuntimeOptionFiles.ControlsFileName, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(runtimeId, RuntimeIds.LarpAmd, StringComparison.OrdinalIgnoreCase);

    public static string Serialize(RuntimeConfigOwner owner) => JsonSerializer.Serialize(owner, JsonOptions);

    public static RuntimeConfigOwner? DeserializeOwner(string? json) => Deserialize<RuntimeConfigOwner>(json);

    public static string Serialize(RuntimeConfigInstallation installation) => JsonSerializer.Serialize(installation, JsonOptions);

    public static RuntimeConfigInstallation? DeserializeInstallation(string? json) => Deserialize<RuntimeConfigInstallation>(json);

    private static T? Deserialize<T>(string? json)
        where T : class
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>The installation whose title files are in the data folder, and each file's SHA-256 as last synced (null: absent).</summary>
public sealed record RuntimeConfigOwner(string InstallationId, string ConfigDirectory, IReadOnlyDictionary<string, string?> Hashes);

/// <summary>Written in a configuration folder so a new version can start from its runtime's latest configuration.</summary>
public sealed record RuntimeConfigInstallation(string InstallationId, string RuntimeId);
