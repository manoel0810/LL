using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LL.App.Services;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Diagnostics;
using LL.Core.Hardware;
using LL.Core.Localization;
using LL.Core.Presets;

namespace LL.App.ViewModels;

public sealed record PreflightIssueDisplay(string Message, PreflightSeverity Severity);

/// <summary>
/// ViewModel for the Play (Start) screen: hardware summary, smart preset, preflight checks, and game launch.
/// </summary>
public sealed partial class PlayViewModel : ViewModelBase
{
    private readonly IHardwareDetector _hardwareDetector;
    private readonly ISmartPresetEngine _smartPresetEngine;
    private readonly ILarpProcessRunner _processRunner;
    private readonly ICrashAdvisor _crashAdvisor;
    private readonly ILocalizationService _localization;
    private readonly LauncherStateStore _state;

    public PlayViewModel(
        IHardwareDetector hardwareDetector,
        ISmartPresetEngine smartPresetEngine,
        ILarpProcessRunner processRunner,
        ICrashAdvisor crashAdvisor,
        ILocalizationService localization,
        LauncherStateStore state)
    {
        ArgumentNullException.ThrowIfNull(hardwareDetector);
        ArgumentNullException.ThrowIfNull(smartPresetEngine);
        ArgumentNullException.ThrowIfNull(processRunner);
        ArgumentNullException.ThrowIfNull(crashAdvisor);
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(state);

        _hardwareDetector = hardwareDetector;
        _smartPresetEngine = smartPresetEngine;
        _processRunner = processRunner;
        _crashAdvisor = crashAdvisor;
        _localization = localization;
        _state = state;

        _statusMessage = _localization.Translate("play.status_idle");

        _state.StateChanged += (_, _) => RefreshDerivedState();
        _localization.CurrentLocaleChanged += (_, _) => RefreshDerivedState();
    }

    public ObservableCollection<PreflightIssueDisplay> PreflightIssues { get; } = [];

    [ObservableProperty]
    private string _gameExecutablePath = string.Empty;

    [ObservableProperty]
    private string _cpuSummary = "-";

    [ObservableProperty]
    private string _gpuSummary = "-";

    [ObservableProperty]
    private string _memorySummary = "-";

    [ObservableProperty]
    private string _driverSummary = "-";

    [ObservableProperty]
    private string _recommendedBadgeText = string.Empty;

    [ObservableProperty]
    private string _cliPreview = string.Empty;

    [ObservableProperty]
    private string _statusMessage;

    [ObservableProperty]
    private bool _canLaunch;

    [ObservableProperty]
    private bool _isLaunching;

    [ObservableProperty]
    private bool _isPreflightClean;

    partial void OnGameExecutablePathChanged(string value)
    {
        if (!string.Equals(_state.GameExecutablePath, value, StringComparison.Ordinal))
        {
            _state.UpdateGameExecutablePath(value);
        }
    }

    [RelayCommand]
    public async Task RefreshHardwareAsync(CancellationToken cancellationToken = default)
    {
        Result<HardwareProfile> result = await _hardwareDetector.DetectAsync(cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            _state.UpdateHardware(result.Value);
        }
    }

    [RelayCommand]
    public void ApplyRecommendedSettings()
    {
        if (_state.Hardware is null)
        {
            return;
        }

        LaunchProfile recommended = _smartPresetEngine.RecommendProfile(_state.Hardware, _state.Profile);
        _state.UpdateProfile(recommended);
    }

    [RelayCommand]
    public async Task LaunchAsync(CancellationToken cancellationToken = default)
    {
        if (IsLaunching)
        {
            return;
        }

        string? tag = _state.ActiveRuntimeTag;
        if (string.IsNullOrWhiteSpace(tag))
        {
            StatusMessage = _localization.Translate("preflight.runtime_missing");
            return;
        }

        Result<LarpInvocationPlan> planResult = LarpConfigMapper.BuildInvocationPlan(_state.Profile, GameExecutablePath);
        if (planResult.IsFailure)
        {
            StatusMessage = _localization.Translate("preflight.game_dir_missing");
            return;
        }

        IsLaunching = true;
        StatusMessage = _localization.Translate("play.launching");
        try
        {
            await _state.SaveOptionsIniAsync(cancellationToken).ConfigureAwait(false);

            Result<int> runResult = await _processRunner
                .RunAsync(tag, planResult.Value, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            if (runResult.IsFailure)
            {
                StatusMessage = _localization.Translate(
                    "play.status_launch_failed",
                    new Dictionary<string, string> { ["message"] = runResult.Error?.Message ?? string.Empty });
                return;
            }

            if (runResult.Value == 0)
            {
                _state.UpdateLastCrashAdvice(null);
                StatusMessage = _localization.Translate("play.status_exited_ok");
            }
            else
            {
                CrashAdvice advice = _crashAdvisor.Analyze(runResult.Value);
                _state.UpdateLastCrashAdvice(advice);
                StatusMessage = _localization.Translate(
                    "play.status_exited_error",
                    new Dictionary<string, string> { ["exitCode"] = runResult.Value.ToString(CultureInfo.InvariantCulture) });
            }
        }
        finally
        {
            IsLaunching = false;
        }
    }

    public void RefreshDerivedState()
    {
        if (!string.Equals(GameExecutablePath, _state.GameExecutablePath, StringComparison.Ordinal))
        {
            GameExecutablePath = _state.GameExecutablePath;
        }

        HardwareProfile? hw = _state.Hardware;
        if (hw is not null)
        {
            CpuSummary = $"{hw.CpuName} ({hw.CpuLogicalCores})";
            GpuSummary = $"{hw.GpuName} · {hw.VramGb:0.#} GB";
            MemorySummary = $"{hw.TotalCommitHeadroomGb:0.#} GB";
            DriverSummary = hw.DriverVersion ?? hw.PciDeviceId ?? "-";

            LaunchProfile rec = _smartPresetEngine.RecommendProfile(hw, _state.Profile);
            RecommendedBadgeText = _localization.Translate(
                "play.recommended_badge",
                new Dictionary<string, string>
                {
                    ["vramGb"] = hw.VramGb.ToString("0.#", CultureInfo.InvariantCulture),
                    ["consoleProfile"] = rec.Console == ConsoleProfile.SeriesX ? "Xbox Series X" : "Xbox Series S"
                });

            bool hasGameExe = !string.IsNullOrWhiteSpace(_state.GameExecutablePath);
            bool hasRuntime = !string.IsNullOrWhiteSpace(_state.ActiveRuntimeTag);
            PreflightReport report = _smartPresetEngine.EvaluatePreflight(hw, hasGameExe, hasRuntime);

            PreflightIssues.Clear();
            foreach (PreflightIssue issue in report.Issues)
            {
                PreflightIssues.Add(new PreflightIssueDisplay(
                    _localization.Translate(issue.LocalizationKey, issue.Parameters),
                    issue.Severity));
            }

            IsPreflightClean = report.Issues.Count == 0;
            CanLaunch = report.CanLaunch && !IsLaunching;
        }
        else
        {
            CanLaunch = false;
            IsPreflightClean = false;
        }

        string exeForPreview = string.IsNullOrWhiteSpace(_state.GameExecutablePath) ? "<game.exe>" : _state.GameExecutablePath;
        Result<LarpInvocationPlan> previewPlan = LarpConfigMapper.BuildInvocationPlan(_state.Profile, exeForPreview);
        if (previewPlan.IsSuccess)
        {
            CliPreview = $"larp.exe {string.Join(' ', previewPlan.Value.Arguments)}";
        }
    }
}
