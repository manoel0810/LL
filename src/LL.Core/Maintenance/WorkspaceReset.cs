using System.Text.Json;
using LL.Core.Common;

namespace LL.Core.Maintenance;

/// <summary>
/// Resetting LL to a clean install: everything in the workspace goes except the saves and their backups.
/// <para>
/// Kept: <c>backups/</c>, and the title's own save data — <c>saves/</c> and <c>storage/</c> inside each title folder
/// (eight hex digits, as <c>7952987A</c>) of <c>data/</c> and of the legacy per-runtime <c>data-runtimes/&lt;runtime&gt;/</c>.
/// Everything else goes: downloaded runtimes, shader caches, each installation's configuration (<c>config/</c>,
/// <c>settings.ini</c>, <c>options.ini</c>, ...), logs, staging, error reports, the launcher's preferences, the game
/// library, user catalogs and translations, and the list of local folders (whose own files, outside the workspace,
/// are never touched).
/// </para>
/// <para>
/// The reset runs at the next start, before LL opens any file of its workspace: the running LL backs the saves up,
/// leaves <see cref="MarkerFileName"/> with its process id and restarts; the new process waits for it to exit.
/// </para>
/// </summary>
public static class WorkspaceReset
{
    /// <summary>In the workspace: a reset is pending.</summary>
    public const string MarkerFileName = ".ll-reset-pending.json";

    /// <summary>In the workspace while a reset runs: what goes is moved here first, then deleted.</summary>
    public const string TrashFolderName = ".ll-reset-trash";

    /// <summary>In <c>logs/</c> after a reset: what was removed and what could not be.</summary>
    public const string ReportFileName = "reset.log";

    private static readonly string[] TitleDataFolders = ["saves", "storage"];

    /// <summary>
    /// Whether a path below the workspace (separated by <c>/</c> or <c>\</c>) is kept, as itself or as a folder that
    /// leads to something kept.
    /// </summary>
    public static ResetDecision Decide(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        string[] parts = relativePath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(static p => p is "." or ".."))
        {
            return ResetDecision.Remove;
        }

        if (Is(parts[0], "backups"))
        {
            return ResetDecision.Keep;
        }

        // data/<title>/(saves|storage)/... and data-runtimes/<runtime>/<title>/(saves|storage)/...
        int titleAt = Is(parts[0], "data") ? 1 : Is(parts[0], "data-runtimes") ? 2 : -1;
        if (titleAt < 0)
        {
            return ResetDecision.Remove;
        }

        if (parts.Length <= titleAt)
        {
            return ResetDecision.Descend;
        }

        if (!IsTitleFolder(parts[titleAt]))
        {
            return ResetDecision.Remove;
        }

        if (parts.Length == titleAt + 1)
        {
            return ResetDecision.Descend;
        }

        return TitleDataFolders.Any(f => Is(parts[titleAt + 1], f)) ? ResetDecision.Keep : ResetDecision.Remove;
    }

    /// <summary>A title's folder: eight hex digits, as <c>7952987A</c>.</summary>
    public static bool IsTitleFolder(string name) =>
        name.Length == 8 && name.All(Uri.IsHexDigit);

    public static string Serialize(WorkspaceResetRequest request) => JsonSerializer.Serialize(request);

    public static Result<WorkspaceResetRequest> Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Result<WorkspaceResetRequest>.Failure("reset.invalid_marker", "The reset marker is empty.");
        }

        try
        {
            return JsonSerializer.Deserialize<WorkspaceResetRequest>(json) is { } request
                ? Result<WorkspaceResetRequest>.Success(request)
                : Result<WorkspaceResetRequest>.Failure("reset.invalid_marker", "The reset marker is empty.");
        }
        catch (JsonException ex)
        {
            return Result<WorkspaceResetRequest>.Failure("reset.invalid_marker", ex.Message);
        }
    }

    private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>What a reset does with one path of the workspace.</summary>
public enum ResetDecision
{
    Remove = 0,
    Keep = 1,

    /// <summary>A folder that may hold something kept: look inside, and remove it only if nothing kept is left.</summary>
    Descend = 2
}

/// <summary>A pending reset: the LL process that asked for it (the new one waits for it to exit).</summary>
public sealed record WorkspaceResetRequest(int ProcessId, DateTimeOffset RequestedAt);

/// <summary>Where a reset is, for the screen shown while it runs.</summary>
public enum WorkspaceResetPhase
{
    WaitingForPrevious = 0,
    Preparing = 1,
    Removing = 2,
    Done = 3
}

/// <summary>Progress of a reset: <paramref name="Done"/> of <paramref name="Total"/> files and folders removed.</summary>
public sealed record WorkspaceResetProgress(WorkspaceResetPhase Phase, int Done, int Total)
{
    /// <summary>0–100; 0 while the total is unknown.</summary>
    public double Percent => Total <= 0 ? 0 : Math.Clamp(Done * 100.0 / Total, 0, 100);
}

/// <summary>What a reset removed and what it could not (a file another program holds).</summary>
public sealed record WorkspaceResetOutcome(int Removed, IReadOnlyList<string> NotRemoved);
