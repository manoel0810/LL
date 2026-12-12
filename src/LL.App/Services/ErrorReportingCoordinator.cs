using System.ComponentModel;
using System.Runtime.InteropServices;
using LL.Core.Diagnostics;

namespace LL.App.Services;

/// <summary>
/// Keeps <see cref="IErrorReporter"/> in step with the launcher: on only while the user allows reports, labelled with the
/// active runtime and hardware, and told when a runtime closes with an error (the diagnosis LL showed, never the log).
/// </summary>
public sealed class ErrorReportingCoordinator : IDisposable
{
    private readonly IErrorReporter _reporter;
    private readonly LauncherStateStore _state;
    private readonly string _appVersion;
    private bool _started;

    public ErrorReportingCoordinator(IErrorReporter reporter, LauncherStateStore state, string appVersion)
    {
        ArgumentNullException.ThrowIfNull(reporter);
        ArgumentNullException.ThrowIfNull(state);
        _reporter = reporter;
        _state = state;
        _appVersion = string.IsNullOrWhiteSpace(appVersion) ? "unknown" : appVersion;
    }

    /// <summary>The context reports would carry now; the Settings preview shows these values.</summary>
    public ErrorReportContext CurrentContext =>
        ErrorReportContext.From(_appVersion, RuntimeInformation.OSDescription, _state.Hardware, _state.ActiveInstallation);

    /// <summary>Applies the saved choice and follows later changes; call once the user settings are loaded.</summary>
    public void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        _reporter.UpdateContext(CurrentContext);
        _reporter.SetEnabled(_state.ErrorReportsEnabled == true);
        _state.PropertyChanged += OnStateChanged;
    }

    public void Dispose() => _state.PropertyChanged -= OnStateChanged;

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(LauncherStateStore.ErrorReportsEnabled):
                _reporter.SetEnabled(_state.ErrorReportsEnabled == true);
                break;
            case nameof(LauncherStateStore.ActiveInstallation):
            case nameof(LauncherStateStore.Hardware):
                _reporter.UpdateContext(CurrentContext);
                break;
            case nameof(LauncherStateStore.LastCrashAdvice) when _state.LastCrashAdvice is { } advice:
                int exitCode = advice.Parameters.TryGetValue("exitCode", out string? code) && int.TryParse(code, out int parsed) ? parsed : 0;
                _reporter.ReportRuntimeExit(new RuntimeExitReport(exitCode, advice.Code));
                break;
        }
    }
}
