using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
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
using LL.Core.Updates;

namespace LL.App.ViewModels;

public sealed record PreflightIssueDisplay(string Message, PreflightSeverity Severity);

public sealed record HomeNotificationItem(
    string Message,
    PreflightSeverity Severity,
    LauncherSection TargetSection);

public sealed partial class CarouselSlideItem : ObservableObject
{
    public CarouselSlideItem(
        string id,
        string title,
        string subtitle,
        string badge,
        Bitmap? bannerImage,
        string? linkedExecutablePath = null)
    {
        Id = id;
        Title = title;
        Subtitle = subtitle;
        Badge = badge;
        BannerImage = bannerImage;
        LinkedExecutablePath = linkedExecutablePath;
    }

    public string Id { get; }
    public string Title { get; }
    public string Subtitle { get; }
    public string Badge { get; }
    public Bitmap? BannerImage { get; }
    public string? LinkedExecutablePath { get; }

    [ObservableProperty]
    private bool _isActive;
}

/// <summary>
/// ViewModel for the Home SPA screen: Minecraft-Launcher-style game carousel,
/// local <c>larp</c> installation importer, smart preset, collapsible alerts/releases, and launch orchestration.
/// </summary>
public sealed partial class PlayViewModel : ViewModelBase
{
    private readonly IHardwareDetector _hardwareDetector;
    private readonly ISmartPresetEngine _smartPresetEngine;
    private readonly ILarpProcessRunner _processRunner;
    private readonly ILarpRuntimeManager _runtimeManager;
    private readonly ILarpUpdateService _larpUpdater;
    private readonly ISelfUpdateService _selfUpdater;
    private readonly ICrashAdvisor _crashAdvisor;
    private readonly ILocalizationService _localization;
    private readonly LauncherStateStore _state;
    private bool _isSyncingInstallation;
    private LarpReleaseInfo? _latestLarpRelease;
    private LarpReleaseInfo? _latestSelfRelease;
    private IReadOnlyList<MissingLarpInstallation> _missingInstallations = [];

    // Status is stored as a localization key (not a translated string) so it re-renders when catalogs load or the
    // language changes; translating once in the constructor produced "[missing:...]" before catalogs were loaded.
    private string? _statusKey;
    private IReadOnlyDictionary<string, string>? _statusArgs;

    public PlayViewModel(
        IHardwareDetector hardwareDetector,
        ISmartPresetEngine smartPresetEngine,
        ILarpProcessRunner processRunner,
        ILarpRuntimeManager runtimeManager,
        ILarpUpdateService larpUpdater,
        ISelfUpdateService selfUpdater,
        ICrashAdvisor crashAdvisor,
        ILocalizationService localization,
        LauncherStateStore state)
    {
        ArgumentNullException.ThrowIfNull(hardwareDetector);
        ArgumentNullException.ThrowIfNull(smartPresetEngine);
        ArgumentNullException.ThrowIfNull(processRunner);
        ArgumentNullException.ThrowIfNull(runtimeManager);
        ArgumentNullException.ThrowIfNull(larpUpdater);
        ArgumentNullException.ThrowIfNull(selfUpdater);
        ArgumentNullException.ThrowIfNull(crashAdvisor);
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(state);

        _hardwareDetector = hardwareDetector;
        _smartPresetEngine = smartPresetEngine;
        _processRunner = processRunner;
        _runtimeManager = runtimeManager;
        _larpUpdater = larpUpdater;
        _selfUpdater = selfUpdater;
        _crashAdvisor = crashAdvisor;
        _localization = localization;
        _state = state;

        _statusMessage = string.Empty;
        SetStatus("play.status_idle");
        _latestReleaseSummary = _localization.Translate("home.releases_loading");

        _state.StateChanged += (_, _) => RefreshDerivedState();
        _state.InstallationsChanged += (_, _) => OnExternalInstallationsChanged();
        _localization.CurrentLocaleChanged += (_, _) =>
        {
            RetranslateStatus();
            RebuildCarouselSlides();
            RefreshDerivedState();
        };

        RebuildCarouselSlides();
    }

    public ObservableCollection<PreflightIssueDisplay> PreflightIssues { get; } = [];

    public ObservableCollection<HomeNotificationItem> Notifications { get; } = [];

    public ObservableCollection<MarkdownBlock> LatestReleaseHighlights { get; } = [];

    public ObservableCollection<CarouselSlideItem> CarouselSlides { get; } = [];

    public ObservableCollection<LocalLarpInstallation> Installations { get; } = [];

    public event EventHandler<LauncherSection>? NavigateRequested;

    [ObservableProperty]
    private CarouselSlideItem? _activeSlide;

    [ObservableProperty]
    private int _activeSlideIndex;

    [ObservableProperty]
    private LocalLarpInstallation? _selectedInstallation;

    [ObservableProperty]
    private string _localInstallationPathInput = string.Empty;

    [ObservableProperty]
    private string _activeInstallationBuildSummary = string.Empty;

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

    [ObservableProperty]
    private string _latestReleaseTag = string.Empty;

    [ObservableProperty]
    private string _latestReleaseSummary;

    [ObservableProperty]
    private bool _hasLatestRelease;

    [ObservableProperty]
    private bool _latestReleaseRequiresShaders;

    [ObservableProperty]
    private bool _hasNotifications;

    [ObservableProperty]
    private int _notificationCount;

    [ObservableProperty]
    private bool _isNotificationsExpanded = true;

    [ObservableProperty]
    private bool _isReleasesExpanded = true;

    [ObservableProperty]
    private bool _isHardwareExpanded = true;

    public bool HasTypedLocalPath => !string.IsNullOrWhiteSpace(LocalInstallationPathInput);

    partial void OnLocalInstallationPathInputChanged(string value) =>
        OnPropertyChanged(nameof(HasTypedLocalPath));

    partial void OnGameExecutablePathChanged(string value)
    {
        if (!string.Equals(_state.GameExecutablePath, value, StringComparison.Ordinal))
        {
            _state.UpdateGameExecutablePath(value);
        }
    }

    partial void OnSelectedInstallationChanged(LocalLarpInstallation? value)
    {
        if (_isSyncingInstallation || value is null)
        {
            return;
        }

        _ = ActivateInstallationAsync(value);
    }

    [RelayCommand]
    public void NextSlide()
    {
        if (CarouselSlides.Count == 0)
        {
            return;
        }

        SelectSlideIndex((ActiveSlideIndex + 1) % CarouselSlides.Count);
    }

    [RelayCommand]
    public void PreviousSlide()
    {
        if (CarouselSlides.Count == 0)
        {
            return;
        }

        int prev = ActiveSlideIndex - 1;
        if (prev < 0)
        {
            prev = CarouselSlides.Count - 1;
        }

        SelectSlideIndex(prev);
    }

    [RelayCommand]
    public void SelectSlide(CarouselSlideItem? slide)
    {
        if (slide is null)
        {
            return;
        }

        int idx = CarouselSlides.IndexOf(slide);
        if (idx >= 0)
        {
            SelectSlideIndex(idx);
        }
    }

    [RelayCommand]
    public void OpenUpdates() => NavigateRequested?.Invoke(this, LauncherSection.Updates);

    [RelayCommand]
    public void ActivateNotification(HomeNotificationItem? item)
    {
        if (item is not null)
        {
            NavigateRequested?.Invoke(this, item.TargetSection);
        }
    }

    [RelayCommand]
    public void ToggleNotificationsExpanded() => IsNotificationsExpanded = !IsNotificationsExpanded;

    [RelayCommand]
    public void ToggleReleasesExpanded() => IsReleasesExpanded = !IsReleasesExpanded;

    [RelayCommand]
    public void ToggleHardwareExpanded() => IsHardwareExpanded = !IsHardwareExpanded;

    public async Task AddCustomTitleSlideAsync(
        string title,
        string executablePath,
        string? coverImagePath = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return;
        }

        string cleanTitle = string.IsNullOrWhiteSpace(title)
            ? Path.GetFileNameWithoutExtension(executablePath)
            : title.Trim();

        GameLibraryEntry entry = new(
            $"title-{Guid.NewGuid():N}"[..14],
            cleanTitle,
            executablePath.Trim(),
            executablePath.Trim(),
            string.IsNullOrWhiteSpace(coverImagePath) ? null : coverImagePath.Trim(),
            _state.Profile.Console);

        await _state.AddOrUpdateLibraryEntryAsync(entry, cancellationToken).ConfigureAwait(false);
        _state.UpdateGameExecutablePath(entry.ExecutablePath);
        RebuildCarouselSlides();
        SelectSlideIndex(0);
    }

    /// <summary>
    /// Startup integrity check: drops installations whose folders vanished from the listing and queues a
    /// Home notification for each (files and <c>data/</c> are never touched). Run it before the library and
    /// installation list load so they never see the stale entries.
    /// </summary>
    public async Task VerifyInstallationsAsync(CancellationToken cancellationToken = default)
    {
        Result<IReadOnlyList<MissingLarpInstallation>>? pruned = await _runtimeManager
            .PruneMissingInstallationsAsync(cancellationToken)
            .ConfigureAwait(false);

        _missingInstallations = pruned is { IsSuccess: true } ? pruned.Value : [];
    }

    [RelayCommand]
    public async Task RefreshInstallationsAsync(CancellationToken cancellationToken = default)
    {
        Result<IReadOnlyList<LocalLarpInstallation>>? allRes = await _runtimeManager
            .GetInstallationsAsync(cancellationToken)
            .ConfigureAwait(false);

        Result<LocalLarpInstallation?>? activeRes = await _runtimeManager
            .GetActiveInstallationAsync(cancellationToken)
            .ConfigureAwait(false);

        void ApplyToUi()
        {
            _isSyncingInstallation = true;
            try
            {
                Installations.Clear();
                if (allRes is { IsSuccess: true })
                {
                    foreach (LocalLarpInstallation inst in allRes.Value)
                    {
                        Installations.Add(inst);
                    }
                }

                LocalLarpInstallation? active = activeRes is { IsSuccess: true } ? activeRes.Value : null;
                SelectedInstallation = active is not null
                    ? Installations.FirstOrDefault(i => string.Equals(i.Id, active.Id, StringComparison.OrdinalIgnoreCase))
                    : Installations.FirstOrDefault();
            }
            finally
            {
                _isSyncingInstallation = false;
            }
        }

        if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
        {
            await Dispatcher.UIThread.InvokeAsync(ApplyToUi);
        }
        else
        {
            ApplyToUi();
        }

        if (SelectedInstallation is not null)
        {
            await _state.ApplyInstallationAsync(SelectedInstallation, cancellationToken).ConfigureAwait(false);
        }

        RefreshDerivedState();
    }

    [RelayCommand]
    public async Task ImportLocalInstallationAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(LocalInstallationPathInput))
        {
            return;
        }

        Result<LocalLarpInstallation> registerRes = await _runtimeManager
            .RegisterExternalInstallationAsync(LocalInstallationPathInput, cancellationToken)
            .ConfigureAwait(false);

        if (registerRes.IsFailure)
        {
            SetRawStatus(registerRes.Error?.Message ?? string.Empty);
            return;
        }

        LocalInstallationPathInput = string.Empty;
        await RefreshInstallationsAsync(cancellationToken).ConfigureAwait(false);
        SetStatus(
            "runtime.imported_ok",
            new Dictionary<string, string> { ["name"] = registerRes.Value.DisplayName });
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
    public async Task RefreshHomeFeedAsync(CancellationToken cancellationToken = default)
    {
        Result<IReadOnlyList<LarpReleaseInfo>>? larpRes = await _larpUpdater
            .FetchReleasesAsync(cancellationToken)
            .ConfigureAwait(false);

        if (larpRes is { IsSuccess: true } && larpRes.Value.Count > 0)
        {
            _latestLarpRelease = larpRes.Value[0];
        }

        Result<LarpReleaseInfo?>? selfRes = await _selfUpdater
            .CheckForUpdateAsync(UpdatesViewModel.CurrentAppVersion, cancellationToken)
            .ConfigureAwait(false);

        if (selfRes is { IsSuccess: true })
        {
            _latestSelfRelease = selfRes.Value;
        }

        RefreshDerivedState();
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
            SetStatus("preflight.runtime_missing");
            return;
        }

        Result<LarpInvocationPlan> planResult = LarpConfigMapper.BuildInvocationPlan(_state.Profile, GameExecutablePath);
        if (planResult.IsFailure)
        {
            SetStatus("preflight.game_dir_missing");
            return;
        }

        IsLaunching = true;
        SetStatus("play.launching");
        try
        {
            await _state.SaveOptionsIniAsync(cancellationToken).ConfigureAwait(false);

            Result<int> runResult = await _processRunner
                .RunAsync(tag, planResult.Value, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            if (runResult.IsFailure)
            {
                SetStatus(
                    "play.status_launch_failed",
                    new Dictionary<string, string> { ["message"] = runResult.Error?.Message ?? string.Empty });
                return;
            }

            if (runResult.Value == 0)
            {
                _state.UpdateLastCrashAdvice(null);
                SetStatus("play.status_exited_ok");
            }
            else
            {
                CrashAdvice advice = _crashAdvisor.Analyze(runResult.Value);
                _state.UpdateLastCrashAdvice(advice);
                SetStatus(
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
        if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(RefreshDerivedStateCore);
            return;
        }

        RefreshDerivedStateCore();
    }

    private void RefreshDerivedStateCore()
    {
        if (!string.Equals(GameExecutablePath, _state.GameExecutablePath, StringComparison.Ordinal))
        {
            GameExecutablePath = _state.GameExecutablePath;
        }

        LocalLarpInstallation? inst = _state.ActiveInstallation;
        if (inst is not null)
        {
            string kindLabel = _localization.Translate(inst.IsManaged ? "runtime.detected_managed" : "runtime.detected_external");
            ActiveInstallationBuildSummary = string.IsNullOrWhiteSpace(inst.DetectedBuildInfo)
                ? $"{inst.DisplayName} · {kindLabel}"
                : $"{inst.DisplayName} · {kindLabel} · {inst.DetectedBuildInfo}";
        }
        else
        {
            ActiveInstallationBuildSummary = _localization.Translate("header.runtime_none");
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

        RefreshReleaseAndNotificationsFeed();

        string exeForPreview = string.IsNullOrWhiteSpace(_state.GameExecutablePath) ? "<game.exe>" : _state.GameExecutablePath;
        Result<LarpInvocationPlan> previewPlan = LarpConfigMapper.BuildInvocationPlan(_state.Profile, exeForPreview);
        if (previewPlan.IsSuccess)
        {
            CliPreview = $"larp.exe {string.Join(' ', previewPlan.Value.Arguments)}";
        }
    }

    private void RefreshReleaseAndNotificationsFeed()
    {
        Notifications.Clear();
        LatestReleaseHighlights.Clear();

        if (_latestLarpRelease is not null)
        {
            HasLatestRelease = true;
            LatestReleaseTag = _latestLarpRelease.TagName;
            LatestReleaseSummary = _latestLarpRelease.Title;

            ChangelogAnalysis analysis = ChangelogParser.Analyze(_latestLarpRelease.BodyMarkdown);
            LatestReleaseRequiresShaders = analysis.RequiresShaderRecompile;

            foreach (ChangelogSection section in analysis.Sections)
            {
                foreach (string item in section.Items.Take(2))
                {
                    if (LatestReleaseHighlights.Count >= 4)
                    {
                        break;
                    }

                    LatestReleaseHighlights.Add(MarkdownDocumentParser.ParseBulletItem(item));
                }
            }

            string? activeBuild = _state.ActiveInstallation?.DetectedBuildInfo ?? _state.ActiveRuntimeTag;
            if (string.IsNullOrWhiteSpace(activeBuild) ||
                !activeBuild.Contains(_latestLarpRelease.TagName.Replace("v2026.12.06-", "", StringComparison.OrdinalIgnoreCase), StringComparison.OrdinalIgnoreCase))
            {
                Notifications.Add(new HomeNotificationItem(
                    _localization.Translate(
                        "home.notif_update_available",
                        new Dictionary<string, string> { ["tag"] = _latestLarpRelease.TagName }),
                    PreflightSeverity.Info,
                    LauncherSection.Updates));
            }

            if (analysis.RequiresShaderRecompile)
            {
                Notifications.Add(new HomeNotificationItem(
                    _localization.Translate(
                        "updates.shader_recompile_warning",
                        new Dictionary<string, string> { ["version"] = _latestLarpRelease.TagName }),
                    PreflightSeverity.Warning,
                    LauncherSection.Updates));
            }
        }
        else
        {
            HasLatestRelease = false;
            LatestReleaseTag = string.Empty;
            LatestReleaseSummary = _localization.Translate("home.releases_none");
            LatestReleaseRequiresShaders = false;
        }

        if (_latestSelfRelease is not null)
        {
            Notifications.Add(new HomeNotificationItem(
                _localization.Translate(
                    "home.notif_self_update",
                    new Dictionary<string, string> { ["tag"] = _latestSelfRelease.TagName }),
                PreflightSeverity.Info,
                LauncherSection.Updates));
        }

        foreach (MissingLarpInstallation missing in _missingInstallations)
        {
            Notifications.Add(new HomeNotificationItem(
                _localization.Translate(
                    missing.IsManaged ? "home.notif_installation_missing_managed" : "home.notif_installation_missing_local",
                    new Dictionary<string, string> { ["name"] = missing.DisplayName, ["path"] = missing.RootPath }),
                PreflightSeverity.Warning,
                LauncherSection.Play));
        }

        if (_state.ActiveInstallation is null)
        {
            Notifications.Add(new HomeNotificationItem(
                _localization.Translate("home.notif_no_runtime"),
                PreflightSeverity.Warning,
                LauncherSection.Updates));
        }

        foreach (PreflightIssueDisplay issue in PreflightIssues.Where(static i => i.Severity != PreflightSeverity.Info))
        {
            if (issue.Message != _localization.Translate("preflight.runtime_missing"))
            {
                LauncherSection target = issue.Severity == PreflightSeverity.Warning
                    ? LauncherSection.Diagnostics
                    : LauncherSection.Play;
                Notifications.Add(new HomeNotificationItem(issue.Message, issue.Severity, target));
            }
        }

        NotificationCount = Notifications.Count;
        HasNotifications = NotificationCount > 0;
    }

    private void SetStatus(string key, IReadOnlyDictionary<string, string>? args = null)
    {
        _statusKey = key;
        _statusArgs = args;
        StatusMessage = _localization.Translate(key, args);
    }

    private void SetRawStatus(string message)
    {
        _statusKey = null;
        _statusArgs = null;
        StatusMessage = message;
    }

    private void RetranslateStatus()
    {
        if (_statusKey is not null)
        {
            StatusMessage = _localization.Translate(_statusKey, _statusArgs);
        }
    }

    private void OnExternalInstallationsChanged() => _ = RefreshInstallationsSafeAsync();

    private async Task RefreshInstallationsSafeAsync()
    {
        try
        {
            await RefreshInstallationsAsync().ConfigureAwait(false);
        }
        catch
        {
            // Keep UI reactive even if a concurrent refresh fails.
        }
    }

    private async Task ActivateInstallationAsync(LocalLarpInstallation installation)
    {
        Result actRes = await _runtimeManager.ActivateTagAsync(installation.Id).ConfigureAwait(false);
        if (actRes.IsSuccess)
        {
            await _state.ApplyInstallationAsync(installation).ConfigureAwait(false);
        }
    }

    private void SelectSlideIndex(int index)
    {
        if (index < 0 || index >= CarouselSlides.Count)
        {
            return;
        }

        for (int i = 0; i < CarouselSlides.Count; i++)
        {
            CarouselSlides[i].IsActive = i == index;
        }

        ActiveSlideIndex = index;
        ActiveSlide = CarouselSlides[index];

        if (!string.IsNullOrWhiteSpace(ActiveSlide.LinkedExecutablePath))
        {
            GameExecutablePath = ActiveSlide.LinkedExecutablePath;
        }
    }

    private void RebuildCarouselSlides()
    {
        int previousIndex = ActiveSlideIndex;
        CarouselSlides.Clear();

        Bitmap? horizon = TryLoadBundledBitmap("avares://LL.App/Assets/Banners/banner-horizon.jpg");
        Bitmap? console = TryLoadBundledBitmap("avares://LL.App/Assets/Banners/banner-console.jpg");
        Bitmap? shaders = TryLoadBundledBitmap("avares://LL.App/Assets/Banners/banner-shaders.jpg");
        Bitmap? controller = TryLoadBundledBitmap("avares://LL.App/Assets/Banners/banner-controller.jpg");
        Bitmap? neonDrive = TryLoadBundledBitmap("avares://LL.App/Assets/Banners/banner-neon-drive.jpg");
        Bitmap? telemetry = TryLoadBundledBitmap("avares://LL.App/Assets/Banners/banner-telemetry.jpg");

        foreach (GameLibraryEntry entry in _state.GameLibrary)
        {
            Bitmap? cover = TryLoadLocalBitmap(entry.CoverImagePath) ?? horizon;
            CarouselSlides.Add(new CarouselSlideItem(
                entry.Id,
                entry.Title,
                entry.Subtitle,
                _localization.Translate("carousel.custom_title_badge"),
                cover,
                entry.ExecutablePath));
        }

        CarouselSlides.Add(new CarouselSlideItem(
            "showcase-horizon",
            _localization.Translate("carousel.slide1_title"),
            _localization.Translate("carousel.slide1_sub"),
            "Xbox Series X|S",
            horizon));

        CarouselSlides.Add(new CarouselSlideItem(
            "showcase-console",
            _localization.Translate("carousel.slide2_title"),
            _localization.Translate("carousel.slide2_sub"),
            "Anti-Lag 2 · XeSS 2x",
            console));

        CarouselSlides.Add(new CarouselSlideItem(
            "showcase-shaders",
            _localization.Translate("carousel.slide3_title"),
            _localization.Translate("carousel.slide3_sub"),
            "BYOF · data/ Safe",
            shaders));

        CarouselSlides.Add(new CarouselSlideItem(
            "showcase-controller",
            _localization.Translate("carousel.slide4_title"),
            _localization.Translate("carousel.slide4_sub"),
            "DualSense · Raw Input",
            controller));

        CarouselSlides.Add(new CarouselSlideItem(
            "showcase-neon-drive",
            _localization.Translate("carousel.slide5_title"),
            _localization.Translate("carousel.slide5_sub"),
            "HDR10 · Borderless",
            neonDrive));

        CarouselSlides.Add(new CarouselSlideItem(
            "showcase-telemetry",
            _localization.Translate("carousel.slide6_title"),
            _localization.Translate("carousel.slide6_sub"),
            "Crash Advisor · Logs",
            telemetry));

        int clampedIndex = CarouselSlides.Count == 0 ? 0 : Math.Clamp(previousIndex, 0, CarouselSlides.Count - 1);
        SelectSlideIndex(clampedIndex);
    }

    private static Bitmap? TryLoadBundledBitmap(string uriString)
    {
        try
        {
            Uri uri = new(uriString);
            if (!AssetLoader.Exists(uri))
            {
                return null;
            }

            using Stream stream = AssetLoader.Open(uri);
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    private static Bitmap? TryLoadLocalBitmap(string? filePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return null;
            }

            return new Bitmap(filePath);
        }
        catch
        {
            return null;
        }
    }
}
