using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LL.Core.Configuration;
using LL.Core.Hardware;
using LL.Core.Presets;
using LL.Core.Runtimes;

namespace LL.App.ViewModels;

/// <summary>What stops Play right now, in the order the user has to fix it.</summary>
public enum PlayBlocker
{
    None = 0,
    Runtime = 1,
    Title = 2,
    System = 3
}

/// <summary>
/// What the Play screen shows: the title being played (cover, name, readiness), the single thing that blocks Play,
/// the result of the last session, a compact system summary and the "new runtime version" notice. The launch,
/// stop, integrity and installation logic lives in <c>PlayViewModel.cs</c>.
/// </summary>
public sealed partial class PlayViewModel
{
    /// <summary>Statuses the hero already says (state pill, blocker line) and the idle placeholder.</summary>
    private static readonly HashSet<string> SilentStatusKeys = new(StringComparer.Ordinal)
    {
        "play.status_idle",
        "play.launching",
        "play.status_running",
        "play.status_checking_title",
        "preflight.runtime_missing",
        "preflight.game_dir_missing"
    };

    private static readonly HashSet<string> SuccessStatusKeys = new(StringComparer.Ordinal)
    {
        "play.status_exited_ok",
        "play.status_closed_by_user",
        "runtime.imported_detected",
        "runtime.imported_detected_channel",
        "runtime.deleted_ok",
        "runtime.deleted_with_data"
    };

    private Bitmap? _defaultHeroImage;
    private bool _defaultHeroImageLoaded;

    /// <summary>Titles the user added (cover + executable); picking one makes it the title Play starts.</summary>
    public ObservableCollection<CarouselSlideItem> LibraryTitles => CarouselSlides;

    public bool HasLibraryTitles => CarouselSlides.Count > 0;

    [ObservableProperty]
    private string _gameTitle = string.Empty;

    [ObservableProperty]
    private Bitmap? _heroImage;

    [ObservableProperty]
    private PlayBlocker _blocker;

    [ObservableProperty]
    private string _blockerText = string.Empty;

    [ObservableProperty]
    private string _heroRuntimeText = string.Empty;

    [ObservableProperty]
    private string _consoleProfileText = string.Empty;

    [ObservableProperty]
    private string _recommendedSummary = string.Empty;

    [ObservableProperty]
    private bool _isRecommendedApplied;

    [ObservableProperty]
    private bool _hasHardware;

    [ObservableProperty]
    private bool _hasUpdateAvailable;

    [ObservableProperty]
    private string _updateAvailableText = string.Empty;

    [ObservableProperty]
    private bool _isAdvancedExpanded;

    public ObservableCollection<PreflightIssueDisplay> SystemIssues { get; } = [];

    public bool HasSystemIssues => SystemIssues.Count > 0;

    /// <summary>Hardware is known and nothing about this PC blocks Play (a missing runtime or title is not a PC problem).</summary>
    public bool IsSystemOk => HasHardware && !HasSystemIssues;

    public string TitleButtonText => _localization.Translate(HasExecutable ? "play.browse_button" : "play.choose_button");

    public bool CanDeleteInstallation => SelectedInstallation is not null && !IsLaunching;

    public bool HasBlocker => Blocker != PlayBlocker.None;

    public bool IsBlockedByRuntime => Blocker == PlayBlocker.Runtime;

    public bool IsBlockedByTitle => Blocker == PlayBlocker.Title;

    /// <summary>Hero state pill: running, ready, or "falta pouco".</summary>
    public bool IsReady => !IsLaunching && !HasBlocker;

    public bool IsNotReady => !IsLaunching && HasBlocker;

    public string HeroStateText => _localization.Translate(
        IsProcessRunning ? "play.state_running"
        : IsLaunching ? "play.state_starting"
        : HasBlocker ? "play.state_blocked"
        : "play.state_ready");

    public string ExecutableFileName =>
        string.IsNullOrWhiteSpace(GameExecutablePath) ? string.Empty : Path.GetFileName(GameExecutablePath.Trim());

    public string ExecutableFolder =>
        string.IsNullOrWhiteSpace(GameExecutablePath) ? string.Empty : Path.GetDirectoryName(GameExecutablePath.Trim()) ?? string.Empty;

    public bool HasExecutable => !string.IsNullOrWhiteSpace(GameExecutablePath);

    public bool IsIntegrityUnknown => HasExecutable && !IsCheckingTitleIntegrity && !IsTitleVerified && !IsTitleUnknownSource;

    /// <summary>The last session's result or an action's outcome; idle and in-progress texts stay out.</summary>
    public bool HasStatus => _statusKey is null
        ? !string.IsNullOrWhiteSpace(StatusMessage)
        : !SilentStatusKeys.Contains(_statusKey) && !string.IsNullOrWhiteSpace(StatusMessage);

    public bool IsStatusSuccess => HasStatus && _statusKey is not null && SuccessStatusKeys.Contains(_statusKey);

    public bool IsStatusError => HasStatus && !IsStatusSuccess && (_statusKey is null || IsErrorKey(_statusKey));

    public bool IsStatusInfo => HasStatus && !IsStatusSuccess && !IsStatusError;

    /// <summary>The library entry for the executable Play starts, if the user added one.</summary>
    private GameLibraryEntry? CurrentLibraryEntry =>
        string.IsNullOrWhiteSpace(GameExecutablePath)
            ? null
            : _state.GameLibrary.FirstOrDefault(e => string.Equals(e.ExecutablePath, GameExecutablePath.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>A readable name for a title executable: its folder name, since the file is usually just game.exe.</summary>
    public static string TitleFromExecutable(string executablePath)
    {
        ArgumentNullException.ThrowIfNull(executablePath);

        // Split on both separators: a Windows-style path (Wine/Proton "Z:\...", a shared settings file) must give the
        // same title on Linux and macOS, where Path only knows '/'.
        string[] parts = executablePath.Trim().Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return string.Empty;
        }

        string folder = parts.Length > 1 && !parts[^2].EndsWith(':') ? parts[^2] : string.Empty;
        return folder.Length > 0 ? folder : Path.GetFileNameWithoutExtension(parts[^1]);
    }

    [RelayCommand]
    public void ToggleAdvancedExpanded() => IsAdvancedExpanded = !IsAdvancedExpanded;

    /// <summary>Hides the last session's result.</summary>
    [RelayCommand]
    public void DismissStatus() => SetStatus("play.status_idle");

    [RelayCommand]
    public void OpenDiagnostics() => NavigateRequested?.Invoke(this, LauncherSection.Diagnostics);

    partial void OnBlockerChanged(PlayBlocker value) => NotifyHeroState();

    partial void OnIsCheckingTitleIntegrityChanged(bool value) => OnPropertyChanged(nameof(IsIntegrityUnknown));

    partial void OnTitleIntegrityChanged(LL.Core.Security.TitleIntegrityStatus value) => OnPropertyChanged(nameof(IsIntegrityUnknown));

    partial void OnStatusMessageChanged(string value) => NotifyStatusState();

    private void NotifyHeroState()
    {
        OnPropertyChanged(nameof(HasBlocker));
        OnPropertyChanged(nameof(IsBlockedByRuntime));
        OnPropertyChanged(nameof(IsBlockedByTitle));
        OnPropertyChanged(nameof(IsReady));
        OnPropertyChanged(nameof(IsNotReady));
        OnPropertyChanged(nameof(HeroStateText));
        OnPropertyChanged(nameof(CanDeleteInstallation));
    }

    private void NotifyStatusState()
    {
        OnPropertyChanged(nameof(HasStatus));
        OnPropertyChanged(nameof(IsStatusSuccess));
        OnPropertyChanged(nameof(IsStatusError));
        OnPropertyChanged(nameof(IsStatusInfo));
    }

    private static bool IsErrorKey(string key) =>
        key.Contains("failed", StringComparison.Ordinal)
        || key.Contains("error", StringComparison.Ordinal)
        || key.Contains("not_found", StringComparison.Ordinal)
        || key is "play.status_close_unsupported" or "play.status_close_timeout";

    /// <summary>Recomputes everything the hero, the setup card and the system card show.</summary>
    private void RefreshPresentation(HardwareProfile? hardware, PreflightReport? report)
    {
        GameLibraryEntry? entry = CurrentLibraryEntry;
        GameTitle = entry?.Title
            ?? (HasExecutable ? TitleFromExecutable(GameExecutablePath) : _localization.Translate("play.title_none"));
        HeroImage = (entry is not null ? CarouselSlides.FirstOrDefault(s => s.Id == entry.Id)?.BannerImage : null) ?? DefaultHeroImage();
        foreach (CarouselSlideItem slide in CarouselSlides)
        {
            slide.IsActive = entry is not null && slide.Id == entry.Id;
        }

        InstallationChoice? runtime = _state.ActiveInstallation is { } active
            ? RuntimeText.Describe(_localization, _state.RuntimeCatalog, active, null)
            : null;
        HeroRuntimeText = runtime is null
            ? _localization.Translate("header.runtime_none")
            : runtime.HasChannel
                ? $"{runtime.RuntimeLabel} · {runtime.ChannelLabel} · {runtime.DisplayName}"
                : $"{runtime.RuntimeLabel} · {runtime.DisplayName}";
        ConsoleProfileText = ConsoleName(_state.Profile.Console);

        HasHardware = hardware is not null;
        if (hardware is not null)
        {
            LaunchProfile recommended = RecommendForActiveRuntime(hardware);
            RecommendedSummary = _localization.Translate(
                "play.recommended_summary",
                new Dictionary<string, string>
                {
                    ["console"] = ConsoleName(recommended.Console),
                    ["vramGb"] = hardware.VramGb.ToString("0.#", CultureInfo.InvariantCulture)
                });
            IsRecommendedApplied = recommended == _state.Profile;
        }
        else
        {
            RecommendedSummary = string.Empty;
            IsRecommendedApplied = false;
        }

        // Problems the setup card does not already show as "pick a runtime / pick the title".
        SystemIssues.Clear();
        foreach (PreflightIssue issue in report?.Issues ?? [])
        {
            if (issue.LocalizationKey is not ("preflight.runtime_missing" or "preflight.game_dir_missing"))
            {
                SystemIssues.Add(new PreflightIssueDisplay(_localization.Translate(issue.LocalizationKey, issue.Parameters), issue.Severity));
            }
        }

        OnPropertyChanged(nameof(HasSystemIssues));
        OnPropertyChanged(nameof(IsSystemOk));
        OnPropertyChanged(nameof(TitleButtonText));

        (Blocker, BlockerText) = (_state.ActiveInstallation, HasExecutable) switch
        {
            (null, _) => (PlayBlocker.Runtime, _localization.Translate("play.blocker_runtime")),
            (_, false) => (PlayBlocker.Title, _localization.Translate("play.blocker_title")),
            _ when hardware is not null && report is { CanLaunch: false } =>
                (PlayBlocker.System, SystemIssues.FirstOrDefault(static i => i.Severity == PreflightSeverity.Error)?.Message
                    ?? _localization.Translate("play.blocker_system")),
            _ => (PlayBlocker.None, string.Empty)
        };

        string activeRuntimeId = _state.ActiveInstallation?.RuntimeId ?? RuntimeIds.LarpAmd;
        HasUpdateAvailable = _latestLarpRelease is { } latest
            && string.Equals(latest.RuntimeId, activeRuntimeId, StringComparison.OrdinalIgnoreCase)
            && !IsReleaseInstalled(latest.TagName);

        // Play switched to another runtime since the last look: fetch that runtime's newest version once.
        if (_homeFeedRuntimeId is not null && !string.Equals(_homeFeedRuntimeId, activeRuntimeId, StringComparison.OrdinalIgnoreCase))
        {
            _homeFeedRuntimeId = activeRuntimeId;
            _ = RefreshHomeFeedSafeAsync();
        }

        UpdateAvailableText = _latestLarpRelease is { } release
            ? _localization.Translate("play.update_available", new Dictionary<string, string> { ["tag"] = release.TagName })
            : string.Empty;

        OnPropertyChanged(nameof(ExecutableFileName));
        OnPropertyChanged(nameof(ExecutableFolder));
        OnPropertyChanged(nameof(HasExecutable));
        OnPropertyChanged(nameof(IsIntegrityUnknown));
        OnPropertyChanged(nameof(HasLibraryTitles));
        NotifyHeroState();
        NotifyStatusState();
    }

    /// <summary>True when some installation already holds this release (managed id segment, name or detected build).</summary>
    private bool IsReleaseInstalled(string tag)
    {
        string segment = ManagedInstallationIds.ToSegment(tag);
        return Installations.Any(i =>
            i.Id.EndsWith("/" + segment, StringComparison.OrdinalIgnoreCase)
            || string.Equals(i.DisplayName, tag, StringComparison.OrdinalIgnoreCase)
            || (i.DetectedBuildInfo?.Contains(tag, StringComparison.OrdinalIgnoreCase) ?? false));
    }

    private async Task RefreshHomeFeedSafeAsync()
    {
        try
        {
            await RefreshHomeFeedAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            // The notice is optional: without the network it simply stays hidden.
        }
    }

    private static string ConsoleName(ConsoleProfile console) =>
        console == ConsoleProfile.SeriesS ? "Xbox Series S" : "Xbox Series X";

    private Bitmap? DefaultHeroImage()
    {
        if (!_defaultHeroImageLoaded)
        {
            _defaultHeroImageLoaded = true;
            _defaultHeroImage = TryLoadBundledBitmap("avares://LL.App/Assets/Banners/banner-horizon.jpg");
        }

        return _defaultHeroImage;
    }
}
