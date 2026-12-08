using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LL.App.Services;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Hardware;
using LL.Core.Localization;
using LL.Core.Presets;
using LL.Core.Setup;
using LL.Core.Updates;

namespace LL.App.ViewModels;

/// <summary>A <c>larp</c> release offered by the wizard, flagged as recommended and/or already installed.</summary>
public sealed record WizardReleaseItem(LarpReleaseInfo Release, bool IsRecommended, bool IsInstalled, string Label);

/// <summary>One recommended setting shown on the wizard's last step.</summary>
public sealed record WizardSettingRow(string Label, string Value);

/// <summary>
/// Optional first-run setup: game folder, <c>larp</c> release (latest suggested) and hardware-based
/// recommended settings. Closing it at any step keeps whatever was already applied and never reopens it on its own.
/// </summary>
public sealed partial class FirstRunWizardViewModel : ViewModelBase
{
    private readonly ILarpUpdateService _larpUpdater;
    private readonly ILarpRuntimeManager _runtimeManager;
    private readonly IHardwareDetector _hardwareDetector;
    private readonly ISmartPresetEngine _presetEngine;
    private readonly ILocalizationService _localization;
    private readonly LauncherStateStore _state;
    private readonly UpdatesViewModel _updates;
    private LaunchProfile? _recommendedProfile;

    public FirstRunWizardViewModel(
        ILarpUpdateService larpUpdater,
        ILarpRuntimeManager runtimeManager,
        IHardwareDetector hardwareDetector,
        ISmartPresetEngine presetEngine,
        ILocalizationService localization,
        LauncherStateStore state,
        UpdatesViewModel updates)
    {
        ArgumentNullException.ThrowIfNull(larpUpdater);
        ArgumentNullException.ThrowIfNull(runtimeManager);
        ArgumentNullException.ThrowIfNull(hardwareDetector);
        ArgumentNullException.ThrowIfNull(presetEngine);
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(updates);

        _larpUpdater = larpUpdater;
        _runtimeManager = runtimeManager;
        _hardwareDetector = hardwareDetector;
        _presetEngine = presetEngine;
        _localization = localization;
        _state = state;
        _updates = updates;

        _localization.CurrentLocaleChanged += (_, _) => RefreshLocalizedText();
    }

    public ObservableCollection<WizardReleaseItem> Releases { get; } = [];

    public ObservableCollection<WizardSettingRow> RecommendedRows { get; } = [];

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGameStep), nameof(IsLarpStep), nameof(IsSettingsStep), nameof(CanGoBack), nameof(StepIndicatorText))]
    [NotifyPropertyChangedFor(nameof(HasReachedLarpStep), nameof(HasReachedSettingsStep), nameof(SkipButtonText))]
    private FirstRunWizardStep _currentStep = FirstRunWizardStep.GameLocation;

    // ── Step 1: game folder ──────────────────────────────────────────────

    [ObservableProperty]
    private string _gameFolderPath = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmGameFolderCommand))]
    private bool _isGameFolderValid;

    [ObservableProperty]
    private string _gameFolderStatus = string.Empty;

    // ── Step 2: larp release ─────────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConfirmReleaseButtonText))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmReleaseCommand))]
    private WizardReleaseItem? _selectedRelease;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWorking))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmReleaseCommand))]
    private bool _isLoadingReleases;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWorking))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmReleaseCommand), nameof(GoBackCommand), nameof(SkipStepCommand))]
    private bool _isInstalling;

    [ObservableProperty]
    private double _installProgress;

    [ObservableProperty]
    private bool _hasReleases;

    [ObservableProperty]
    private string _larpStatus = string.Empty;

    // ── Step 3: recommended settings ─────────────────────────────────────

    [ObservableProperty]
    private string _hardwareSummary = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyRecommendedAndFinishCommand))]
    private bool _hasRecommendation;

    [ObservableProperty]
    private string _settingsStatus = string.Empty;

    public bool IsGameStep => CurrentStep == FirstRunWizardStep.GameLocation;

    public bool IsLarpStep => CurrentStep == FirstRunWizardStep.LarpVersion;

    public bool IsSettingsStep => CurrentStep == FirstRunWizardStep.RecommendedSettings;

    public bool IsWorking => IsLoadingReleases || IsInstalling;

    public bool HasReachedLarpStep => CurrentStep >= FirstRunWizardStep.LarpVersion;

    public bool HasReachedSettingsStep => CurrentStep >= FirstRunWizardStep.RecommendedSettings;

    public string SkipButtonText => _localization.Translate(
        IsSettingsStep ? "wizard.finish_without_applying" : "wizard.skip_step");

    public bool CanGoBack => FirstRunWizardPolicy.Previous(CurrentStep) is not null;

    public string StepIndicatorText => _localization.Translate(
        "wizard.step_indicator",
        new Dictionary<string, string>
        {
            ["current"] = ((int)CurrentStep + 1).ToString(CultureInfo.InvariantCulture),
            ["total"] = FirstRunWizardPolicy.StepCount.ToString(CultureInfo.InvariantCulture)
        });

    public string ConfirmReleaseButtonText => _localization.Translate(
        SelectedRelease is { IsInstalled: true } ? "wizard.larp_use_installed" : "wizard.larp_install");

    /// <summary>Opens the wizard at the first step, pre-filled with the current game path.</summary>
    [RelayCommand]
    public void Open()
    {
        CurrentStep = FirstRunWizardStep.GameLocation;
        GameFolderPath = _state.GameExecutablePath;
        ValidateGameFolder();
        LarpStatus = string.Empty;
        SettingsStatus = string.Empty;
        InstallProgress = 0;
        IsOpen = true;
    }

    /// <summary>Closes the wizard; the user finishes setup on their own and it will not reopen automatically.</summary>
    [RelayCommand]
    public void Close()
    {
        if (IsInstalling)
        {
            return;
        }

        IsOpen = false;
        _state.MarkFirstRunWizardCompleted();
    }

    partial void OnGameFolderPathChanged(string value) => ValidateGameFolder();

    [RelayCommand(CanExecute = nameof(IsGameFolderValid))]
    public async Task ConfirmGameFolderAsync(CancellationToken cancellationToken = default)
    {
        _state.UpdateGameExecutablePath(GameFolderPath.Trim());
        await GoToStepAsync(FirstRunWizardStep.LarpVersion, cancellationToken).ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanConfirmRelease))]
    public async Task ConfirmReleaseAsync(CancellationToken cancellationToken = default)
    {
        if (SelectedRelease is null)
        {
            return;
        }

        LarpReleaseInfo release = SelectedRelease.Release;
        IsInstalling = true;
        InstallProgress = 0;
        try
        {
            Result outcome;
            if (SelectedRelease.IsInstalled)
            {
                LarpStatus = _localization.Translate("wizard.larp_activating", Tag(release));
                outcome = await _runtimeManager.ActivateTagAsync(release.TagName, cancellationToken).ConfigureAwait(true);
            }
            else
            {
                LarpStatus = _localization.Translate("wizard.larp_installing", Tag(release));
                UiProgress<double> progress = new(p => InstallProgress = p * 100.0);
                Result<string> installed = await _larpUpdater.InstallReleaseAsync(release, progress, cancellationToken).ConfigureAwait(true);
                outcome = installed.IsSuccess ? Result.Success() : Result.Failure(installed.Error!);
            }

            if (outcome.IsFailure)
            {
                LarpStatus = _localization.Translate(
                    "wizard.larp_failed",
                    new Dictionary<string, string> { ["error"] = outcome.Error?.Message ?? string.Empty });
                return;
            }

            await _updates.RefreshLocalStateAsync(cancellationToken).ConfigureAwait(true);
            _state.NotifyInstallationsChanged();
            LarpStatus = _localization.Translate("wizard.larp_ready", Tag(release));
        }
        finally
        {
            IsInstalling = false;
        }

        await GoToStepAsync(FirstRunWizardStep.RecommendedSettings, cancellationToken).ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task RetryLoadReleasesAsync(CancellationToken cancellationToken = default) =>
        await LoadReleasesAsync(cancellationToken).ConfigureAwait(true);

    [RelayCommand(CanExecute = nameof(CanNavigate))]
    public async Task SkipStepAsync(CancellationToken cancellationToken = default)
    {
        FirstRunWizardStep? next = FirstRunWizardPolicy.Next(CurrentStep);
        if (next is null)
        {
            Close();
            return;
        }

        await GoToStepAsync(next.Value, cancellationToken).ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanNavigate))]
    public void GoBack()
    {
        if (FirstRunWizardPolicy.Previous(CurrentStep) is { } previous)
        {
            CurrentStep = previous;
        }
    }

    [RelayCommand(CanExecute = nameof(HasRecommendation))]
    public async Task ApplyRecommendedAndFinishAsync(CancellationToken cancellationToken = default)
    {
        if (_recommendedProfile is null)
        {
            return;
        }

        _state.UpdateProfile(_recommendedProfile);
        if (_state.ActiveInstallation is not null)
        {
            Result saved = await _state.SaveOptionsIniAsync(cancellationToken).ConfigureAwait(true);
            if (saved.IsFailure)
            {
                SettingsStatus = saved.Error?.Message ?? string.Empty;
                return;
            }
        }

        Close();
    }

    private bool CanConfirmRelease() => SelectedRelease is not null && !IsLoadingReleases && !IsInstalling;

    private bool CanNavigate() => !IsInstalling;

    private async Task GoToStepAsync(FirstRunWizardStep step, CancellationToken cancellationToken)
    {
        CurrentStep = step;
        if (step == FirstRunWizardStep.LarpVersion && Releases.Count == 0)
        {
            await LoadReleasesAsync(cancellationToken).ConfigureAwait(true);
        }
        else if (step == FirstRunWizardStep.RecommendedSettings)
        {
            await BuildRecommendationAsync(cancellationToken).ConfigureAwait(true);
        }
    }

    private void ValidateGameFolder()
    {
        string path = GameFolderPath.Trim();
        if (path.Length == 0)
        {
            IsGameFolderValid = false;
            GameFolderStatus = _localization.Translate("wizard.game_hint");
            return;
        }

        string exe = LarpConfigMapper.ResolveTitleExecutable(path);
        IsGameFolderValid = File.Exists(exe);
        GameFolderStatus = _localization.Translate(
            IsGameFolderValid ? "wizard.game_found" : "wizard.game_not_found",
            new Dictionary<string, string>
            {
                ["exe"] = LarpConfigMapper.TitleExecutableName,
                ["path"] = exe
            });
    }

    private async Task LoadReleasesAsync(CancellationToken cancellationToken)
    {
        IsLoadingReleases = true;
        LarpStatus = _localization.Translate("wizard.larp_loading");
        try
        {
            Result<IReadOnlyList<LarpReleaseInfo>> fetched = await _larpUpdater.FetchReleasesAsync(cancellationToken).ConfigureAwait(true);
            if (fetched.IsFailure)
            {
                LarpStatus = _localization.Translate(
                    "wizard.larp_fetch_failed",
                    new Dictionary<string, string> { ["error"] = fetched.Error?.Message ?? string.Empty });
                return;
            }

            Result<IReadOnlyList<string>>? installedResult = await _runtimeManager.GetInstalledTagsAsync(cancellationToken).ConfigureAwait(true);
            HashSet<string> installed = installedResult is { IsSuccess: true }
                ? new HashSet<string>(installedResult.Value, StringComparer.OrdinalIgnoreCase)
                : [];

            LarpReleaseInfo? recommended = FirstRunWizardPolicy.PickRecommendedRelease(fetched.Value);

            Releases.Clear();
            foreach (LarpReleaseInfo release in fetched.Value.OrderByDescending(static r => r.PublishedAt))
            {
                bool isRecommended = ReferenceEquals(release, recommended);
                bool isInstalled = installed.Contains(release.TagName);
                Releases.Add(new WizardReleaseItem(release, isRecommended, isInstalled, BuildReleaseLabel(release, isRecommended, isInstalled)));
            }

            HasReleases = Releases.Count > 0;
            SelectedRelease = Releases.FirstOrDefault(static r => r.IsRecommended) ?? Releases.FirstOrDefault();
            LarpStatus = Releases.Count == 0
                ? _localization.Translate("wizard.larp_none")
                : _localization.Translate("wizard.larp_suggestion");
        }
        finally
        {
            IsLoadingReleases = false;
        }
    }

    private async Task BuildRecommendationAsync(CancellationToken cancellationToken)
    {
        SettingsStatus = string.Empty;
        HardwareProfile? hardware = _state.Hardware;
        if (hardware is null)
        {
            HardwareSummary = _localization.Translate("wizard.settings_detecting");
            Result<HardwareProfile>? detected = await _hardwareDetector.DetectAsync(cancellationToken).ConfigureAwait(true);
            if (detected is { IsSuccess: true })
            {
                _state.UpdateHardware(detected.Value);
                hardware = detected.Value;
            }
        }

        RecommendedRows.Clear();
        if (hardware is null)
        {
            _recommendedProfile = null;
            HasRecommendation = false;
            HardwareSummary = _localization.Translate("wizard.settings_no_hardware");
            return;
        }

        _recommendedProfile = _presetEngine.RecommendProfile(hardware, _state.Profile);
        HasRecommendation = true;
        HardwareSummary = $"{hardware.GpuName} · {hardware.VramGb:0.#} GB VRAM · {hardware.CpuName}";
        FillRecommendedRows(_recommendedProfile);
    }

    private void FillRecommendedRows(LaunchProfile p)
    {
        RecommendedRows.Clear();
        RecommendedRows.Add(new WizardSettingRow(
            _localization.Translate("graphics.console_label"),
            p.Console == ConsoleProfile.SeriesX ? "Xbox Series X" : "Xbox Series S"));
        RecommendedRows.Add(new WizardSettingRow(_localization.Translate("graphics.display_mode_label"), p.DisplayMode.ToString()));
        RecommendedRows.Add(new WizardSettingRow(_localization.Translate("graphics.upscaler_label"), p.Upscaler.ToString()));
        RecommendedRows.Add(new WizardSettingRow(_localization.Translate("graphics.framegen_label"), p.FrameGeneration.ToString()));
        RecommendedRows.Add(new WizardSettingRow(_localization.Translate("graphics.low_latency_label"), p.LowLatency.ToString()));
        RecommendedRows.Add(new WizardSettingRow(
            _localization.Translate("graphics.stream_budget_label"),
            p.StreamBudgetMb is int mb
                ? mb.ToString(CultureInfo.InvariantCulture)
                : _localization.Translate("wizard.settings_auto")));
        RecommendedRows.Add(new WizardSettingRow(
            _localization.Translate("wizard.settings_hdr"),
            _localization.Translate(p.HdrEnabled ? "wizard.yes" : "wizard.no")));
    }

    private string BuildReleaseLabel(LarpReleaseInfo release, bool isRecommended, bool isInstalled)
    {
        string label = $"{release.TagName} · {release.PublishedAt.LocalDateTime:dd/MM/yyyy}";
        if (isRecommended)
        {
            label += " · " + _localization.Translate("wizard.larp_recommended_tag");
        }

        if (isInstalled)
        {
            label += " · " + _localization.Translate("wizard.larp_installed_tag");
        }

        return label;
    }

    private void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(StepIndicatorText));
        OnPropertyChanged(nameof(ConfirmReleaseButtonText));
        OnPropertyChanged(nameof(SkipButtonText));
        ValidateGameFolder();
        if (_recommendedProfile is not null)
        {
            FillRecommendedRows(_recommendedProfile);
        }

        string? selectedTag = SelectedRelease?.Release.TagName;
        WizardReleaseItem[] relabeled = [.. Releases.Select(item =>
            item with { Label = BuildReleaseLabel(item.Release, item.IsRecommended, item.IsInstalled) })];
        Releases.Clear();
        foreach (WizardReleaseItem item in relabeled)
        {
            Releases.Add(item);
        }

        SelectedRelease = Releases.FirstOrDefault(r => r.Release.TagName == selectedTag);
    }

    private static Dictionary<string, string> Tag(LarpReleaseInfo release) => new() { ["tag"] = release.TagName };
}
