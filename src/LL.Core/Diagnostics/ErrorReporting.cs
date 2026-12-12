using System.Text.RegularExpressions;
using LL.Core.Hardware;
using LL.Core.Updates;

namespace LL.Core.Diagnostics;

/// <summary>
/// What an anonymous error report says about where it happened: LL, the system and the active runtime. Nothing in it
/// names the user, the machine or a path; <see cref="ErrorReportPreview"/> shows these values to the user as sent.
/// </summary>
public sealed record ErrorReportContext(
    string AppVersion,
    string OperatingSystem,
    string? GpuVendor = null,
    string? GpuModel = null,
    string? RuntimeId = null,
    string? RuntimeVersion = null,
    string? RuntimeChannel = null)
{
    public static ErrorReportContext Empty { get; } = new("unknown", "unknown");

    /// <summary>
    /// The context for the current state. A managed installation's version is its id's last segment
    /// (<c>larpcity/windows-nvidia/v1.3.0</c> → <c>v1.3.0</c>); a local folder only says <c>local</c>, since its name is the
    /// user's own folder name.
    /// </summary>
    public static ErrorReportContext From(
        string appVersion,
        string operatingSystem,
        HardwareProfile? hardware,
        LocalLarpInstallation? installation) =>
        new(
            appVersion,
            operatingSystem,
            hardware is { GpuVendor: not LL.Core.Hardware.GpuVendor.Unknown } ? hardware.GpuVendor.ToString() : null,
            string.IsNullOrWhiteSpace(hardware?.GpuName) ? null : hardware.GpuName.Trim(),
            installation?.RuntimeId,
            installation switch
            {
                null => null,
                { IsManaged: false } => "local",
                _ => installation.Id.Split('/', '\\')[^1]
            },
            installation?.ChannelId);
}

/// <summary>A runtime that closed with an error code, as reported: the code and the diagnosis LL gave, never its log.</summary>
public sealed record RuntimeExitReport(int ExitCode, string AdviceCode);

/// <summary>
/// Sends anonymous error reports while the user allows it. Disabled until <see cref="SetEnabled"/> turns it on; turning it
/// off stops sending at once and drops reports still waiting to be sent.
/// </summary>
public interface IErrorReporter
{
    public bool IsEnabled { get; }

    public void SetEnabled(bool enabled);

    public void UpdateContext(ErrorReportContext context);

    /// <summary>An exception LL did not handle; <paramref name="source"/> says where it was caught (e.g. <c>ui-thread</c>).</summary>
    public void ReportException(Exception exception, string source);

    public void ReportRuntimeExit(RuntimeExitReport report);
}

/// <summary>Takes out of report text what could identify the user: their name, home folder, other paths and e-mails.</summary>
public static partial class ErrorReportSanitizer
{
    public const string HomeToken = "<HOME>";
    public const string UserToken = "<USER>";
    public const string PathToken = "<PATH>";
    public const string EmailToken = "<EMAIL>";

    /// <summary>
    /// The home folder becomes <see cref="HomeToken"/> and the user name <see cref="UserToken"/>; any other absolute path
    /// keeps only its file name (<c>&lt;PATH&gt;/game.exe</c>), and e-mail addresses become <see cref="EmailToken"/>.
    /// </summary>
    public static string Sanitize(string? text, string? userName, string? userProfilePath)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string result = text;
        if (!string.IsNullOrWhiteSpace(userProfilePath))
        {
            string trimmed = userProfilePath.TrimEnd('\\', '/');
            foreach (string variant in new[] { trimmed, trimmed.Replace('\\', '/'), trimmed.Replace('/', '\\') }.Distinct(StringComparer.Ordinal))
            {
                result = result.Replace(variant, HomeToken, StringComparison.OrdinalIgnoreCase);
            }
        }

        result = EmailRegex().Replace(result, EmailToken);
        // Quoted first ('C:\My Games\x.exe', as .NET exceptions quote paths), so folder names with spaces go whole.
        result = QuotedWindowsPathRegex().Replace(result, static m => m.Groups["q"].Value + KeepFileName(m.Groups["path"].Value) + m.Groups["q"].Value);
        result = WindowsPathRegex().Replace(result, static m => KeepFileName(m.Value));
        result = UnixPathRegex().Replace(result, static m => m.Groups["lead"].Value + KeepFileName(m.Groups["path"].Value));

        // Short names ("a", "pc") would also match ordinary words; those are left alone.
        if (!string.IsNullOrWhiteSpace(userName) && userName.Trim().Length >= 3)
        {
            result = Regex.Replace(result, $@"\b{Regex.Escape(userName.Trim())}\b", UserToken, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        return result;
    }

    private static string KeepFileName(string path)
    {
        string trimmed = path.TrimEnd('\\', '/');
        int cut = trimmed.LastIndexOfAny(['\\', '/']);
        string name = cut >= 0 ? trimmed[(cut + 1)..] : string.Empty;
        return name.Length == 0 || name.Contains(HomeToken, StringComparison.Ordinal) ? PathToken : $"{PathToken}/{name}";
    }

    [GeneratedRegex(@"(?<q>['""])(?<path>(?:[A-Za-z]:|\\\\[^\\\s'""]+)[\\/][^'""\r\n]*)\k<q>", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedWindowsPathRegex();

    // C:\dir\file.ext or \\server\share\file: a drive or UNC root, then characters a path keeps until a quote or space break.
    [GeneratedRegex(@"(?:[A-Za-z]:|\\\\[^\\\s'""<>|]+)[\\/][^\s'""<>|:*?]*", RegexOptions.CultureInvariant)]
    private static partial Regex WindowsPathRegex();

    // /home/x/..., /Users/x/..., /mnt/..., /media/..., /run/media/...: absolute paths that usually carry a user's folders.
    [GeneratedRegex(@"(?<lead>^|[\s'""(=])(?<path>/(?:home|Users|mnt|media|run/media|var/home)/[^\s'"")]*)", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex UnixPathRegex();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex EmailRegex();
}

/// <summary>The fields every report carries, with the values that would be sent now, for the "what is sent" view.</summary>
public static class ErrorReportPreview
{
    public static IReadOnlyList<KeyValuePair<string, string>> Fields(ErrorReportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return
        [
            new("app_version", context.AppVersion),
            new("os", context.OperatingSystem),
            new("gpu_vendor", context.GpuVendor ?? "-"),
            new("gpu_model", context.GpuModel ?? "-"),
            new("runtime", context.RuntimeId ?? "-"),
            new("runtime_version", context.RuntimeVersion ?? "-"),
            new("runtime_channel", context.RuntimeChannel ?? "-")
        ];
    }
}
