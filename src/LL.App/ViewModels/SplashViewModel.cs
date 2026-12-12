using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using LL.Core.Localization;
using LL.Core.Maintenance;

namespace LL.App.ViewModels;

/// <summary>
/// What the startup splash shows while the main window and its first data load are prepared, and while a reset asked
/// for in Settings runs (status line and a determinate bar once the number of files is known).
/// </summary>
public sealed partial class SplashViewModel : ObservableObject
{
    private readonly ILocalizationService _localization;

    public SplashViewModel(ILocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(localization);
        _localization = localization;
        VersionTag = localization.Translate(
            "app.version_tag",
            new Dictionary<string, string> { ["version"] = UpdatesViewModel.CurrentAppVersion.ToString(3) });
        _statusText = localization.Translate("splash.loading");
    }

    public string VersionTag { get; }

    [ObservableProperty]
    private string _statusText;

    [ObservableProperty]
    private bool _isProgressIndeterminate = true;

    [ObservableProperty]
    private double _progressValue;

    /// <summary>True while a reset runs: the splash says what is kept.</summary>
    [ObservableProperty]
    private bool _isResetting;

    public void BeginReset()
    {
        IsResetting = true;
        ReportReset(new WorkspaceResetProgress(WorkspaceResetPhase.WaitingForPrevious, 0, 0));
    }

    public void ReportReset(WorkspaceResetProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        IsProgressIndeterminate = progress.Phase != WorkspaceResetPhase.Removing || progress.Total <= 0;
        ProgressValue = progress.Percent;
        StatusText = progress.Phase switch
        {
            WorkspaceResetPhase.WaitingForPrevious => _localization.Translate("splash.reset_waiting"),
            WorkspaceResetPhase.Preparing => _localization.Translate("splash.reset_preparing"),
            WorkspaceResetPhase.Removing => _localization.Translate("splash.reset_removing", new Dictionary<string, string>
            {
                ["percent"] = progress.Percent.ToString("0", CultureInfo.InvariantCulture)
            }),
            _ => _localization.Translate("splash.reset_done")
        };
    }

    public void EndReset()
    {
        ReportReset(new WorkspaceResetProgress(WorkspaceResetPhase.Done, 1, 1));
        IsProgressIndeterminate = true;
    }
}
