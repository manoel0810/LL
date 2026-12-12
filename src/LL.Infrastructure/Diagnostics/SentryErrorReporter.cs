using LL.Core.Diagnostics;
using Sentry;
using Sentry.Protocol;

namespace LL.Infrastructure.Diagnostics;

/// <summary>Where reports go and how they are labelled; the DSN only lets an app send events to LL's Sentry project.</summary>
public sealed record ErrorReportingOptions(
    string Dsn = ErrorReportingOptions.LlDsn,
    string? CacheDirectory = null,
    string Environment = "production",
    string? AppVersion = null)
{
    public const string LlDsn = "https://e0c1e61bc285abc8502ac6bc5f4f96b6@o4512589569589248.ingest.us.sentry.io/4512589587611648";

    /// <summary>LL's version without the commit suffix (<c>0.5.0+abc123</c> → <c>0.5.0</c>).</summary>
    public static string CurrentAppVersion()
    {
        string? informational = typeof(ErrorReportingOptions).Assembly
            .GetCustomAttributes(typeof(global::System.Reflection.AssemblyInformationalVersionAttribute), inherit: false)
            .OfType<global::System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion;
        return string.IsNullOrWhiteSpace(informational) ? "unknown" : informational.Split('+')[0];
    }
}

/// <summary>
/// <see cref="IErrorReporter"/> over the Sentry SDK. The SDK is started only once the user allows reports, never collects
/// personal data (<c>SendDefaultPii</c> off, no sessions, no breadcrumbs, no install id) and every event passes
/// <see cref="Scrub"/> before it leaves: no machine or user name, paths cut to file names. Turning reports off closes the
/// SDK and deletes the reports still queued on disk.
/// </summary>
public sealed class SentryErrorReporter : IErrorReporter, IDisposable
{
    private readonly ErrorReportingOptions _options;
    private readonly object _gate = new();
    private IDisposable? _sdk;
    private ErrorReportContext _context = ErrorReportContext.Empty;
    private volatile bool _enabled;

    public SentryErrorReporter(ErrorReportingOptions? options = null)
    {
        _options = options ?? new ErrorReportingOptions();
    }

    public bool IsEnabled => _enabled;

    public void SetEnabled(bool enabled)
    {
        lock (_gate)
        {
            _enabled = enabled;
            if (enabled && _sdk is null && !string.IsNullOrWhiteSpace(_options.Dsn))
            {
                _sdk = SentrySdk.Init(Configure);
                ApplyContext();
            }
            else if (!enabled && _sdk is not null)
            {
                _sdk.Dispose();
                _sdk = null;
                DeleteQueuedReports();
            }
            else if (!enabled)
            {
                DeleteQueuedReports();
            }
        }
    }

    public void UpdateContext(ErrorReportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        lock (_gate)
        {
            _context = context;
            if (_sdk is not null)
            {
                ApplyContext();
            }
        }
    }

    public void ReportException(Exception exception, string source)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (!_enabled)
        {
            return;
        }

        SentrySdk.CaptureException(exception, scope => scope.SetTag("source", source));
    }

    public void ReportRuntimeExit(RuntimeExitReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (!_enabled)
        {
            return;
        }

        string runtime = _context.RuntimeId ?? "unknown";
        SentrySdk.CaptureMessage($"Runtime {runtime} exited with code {report.ExitCode} ({report.AdviceCode})", scope =>
        {
            scope.Level = SentryLevel.Warning;
            scope.SetTag("source", "runtime-exit");
            scope.SetTag("exit_code", report.ExitCode.ToString(global::System.Globalization.CultureInfo.InvariantCulture));
            scope.SetTag("advice", report.AdviceCode);
            // One issue per runtime, diagnosis and code, whatever the version: they share a cause more often than not.
            scope.SetFingerprint(["runtime-exit", runtime, report.AdviceCode, report.ExitCode.ToString(global::System.Globalization.CultureInfo.InvariantCulture)]);
        });
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _sdk?.Dispose();
            _sdk = null;
        }
    }

    private void Configure(SentryOptions o)
    {
        o.Dsn = _options.Dsn;
        o.Release = $"ll@{_options.AppVersion ?? ErrorReportingOptions.CurrentAppVersion()}";
        o.Environment = _options.Environment;
        o.IsGlobalModeEnabled = true;
        o.SendDefaultPii = false;
        o.AutoSessionTracking = false;
        o.MaxBreadcrumbs = 0;
        o.ServerName = string.Empty;
        o.CacheDirectoryPath = _options.CacheDirectory;
        o.SetBeforeSend((e, _) => _enabled ? Scrub(e, global::System.Environment.UserName, global::System.Environment.GetFolderPath(global::System.Environment.SpecialFolder.UserProfile)) : null);
    }

    private void ApplyContext()
    {
        ErrorReportContext context = _context;
        SentrySdk.ConfigureScope(scope =>
        {
            foreach (KeyValuePair<string, string> field in ErrorReportPreview.Fields(context))
            {
                scope.SetTag(field.Key, field.Value);
            }
        });
    }

    /// <summary>Removes what could identify the user or the machine from an event, right before it is sent.</summary>
    public static SentryEvent Scrub(SentryEvent sentryEvent, string? userName, string? userProfilePath)
    {
        ArgumentNullException.ThrowIfNull(sentryEvent);
        string Clean(string? text) => ErrorReportSanitizer.Sanitize(text, userName, userProfilePath);

        sentryEvent.ServerName = null;
        sentryEvent.User = new SentryUser();
        sentryEvent.Contexts.Device.Name = null;

        if (sentryEvent.Message is { } message)
        {
            sentryEvent.Message = new SentryMessage
            {
                Message = message.Message is null ? null : Clean(message.Message),
                Formatted = message.Formatted is null ? null : Clean(message.Formatted)
            };
        }

        foreach (SentryException exception in sentryEvent.SentryExceptions ?? [])
        {
            exception.Value = exception.Value is null ? null : Clean(exception.Value);
            foreach (SentryStackFrame frame in exception.Stacktrace?.Frames ?? [])
            {
                frame.AbsolutePath = frame.AbsolutePath is null ? null : Clean(frame.AbsolutePath);
                frame.FileName = frame.FileName is null ? null : Clean(frame.FileName);
            }
        }

        return sentryEvent;
    }

    private void DeleteQueuedReports()
    {
        if (string.IsNullOrWhiteSpace(_options.CacheDirectory) || !Directory.Exists(_options.CacheDirectory))
        {
            return;
        }

        try
        {
            Directory.Delete(_options.CacheDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: with reports off, nothing in the folder is sent anyway.
        }
    }
}
