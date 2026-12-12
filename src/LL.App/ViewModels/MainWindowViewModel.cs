using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LL.App.Services;
using LL.Core.Configuration;
using LL.Core.Localization;
using LL.Core.Setup;

namespace LL.App.ViewModels;

public enum LauncherSection
{
    Play = 0,
    Graphics = 1,
    Controls = 2,
    Updates = 3,
    Diagnostics = 4,
    Settings = 5,
    RuntimeOptions = 6
}

/// <summary>
/// Root SPA shell ViewModel orchestrating collapsible sidebar navigation, auto-fetching updates,
/// expandable notifications drawer, version tag, and persistent theme/settings initialization.
/// </summary>
public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly ILocalizationService _localization;
    private readonly LauncherStateStore _state;

    public MainWindowViewModel(
        PlayViewModel play,
        GraphicsViewModel graphics,
        ControlsViewModel controls,
        RuntimeOptionsViewModel runtimeOptions,
        UpdatesViewModel updates,
        DiagnosticsViewModel diagnostics,
        SettingsViewModel settings,
        FirstRunWizardViewModel wizard,
        ILocalizationService localization,
        LauncherStateStore state)
    {
        ArgumentNullException.ThrowIfNull(play);
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentNullException.ThrowIfNull(controls);
        ArgumentNullException.ThrowIfNull(runtimeOptions);
        ArgumentNullException.ThrowIfNull(updates);
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(wizard);
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(state);

        Play = play;
        Graphics = graphics;
        Controls = controls;
        RuntimeOptions = runtimeOptions;
        Updates = updates;
        Diagnostics = diagnostics;
        Settings = settings;
        Wizard = wizard;
        _localization = localization;
        _state = state;

        _currentContent = Play;
        _activeRuntimeSummary = string.Empty;
        _activeSectionTitle = string.Empty;
        _themeToggleLabel = string.Empty;
        _notificationsBadgeText = string.Empty;
        _appVersionTag = string.Empty;

        Play.NavigateRequested += (_, section) => NavigateTo(section);
        Diagnostics.NavigateRequested += (_, section) => NavigateTo(section);
        Settings.SetupWizardRequested += (_, _) => Wizard.Open();
        Play.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayViewModel.NotificationCount))
            {
                RefreshHeaderChrome();
            }
        };

        _state.StateChanged += (_, _) => RefreshHeaderChrome();
        _state.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LauncherStateStore.ErrorReportsEnabled))
            {
                OnPropertyChanged(nameof(ShowErrorReportsPrompt));
            }
        };
        Wizard.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FirstRunWizardViewModel.IsOpen))
            {
                OnPropertyChanged(nameof(ShowErrorReportsPrompt));
            }
        };
        _localization.CurrentLocaleChanged += (_, _) => RefreshHeaderChrome();
        RefreshHeaderChrome();
    }

    public PlayViewModel Play { get; }
    public GraphicsViewModel Graphics { get; }
    public ControlsViewModel Controls { get; }
    public RuntimeOptionsViewModel RuntimeOptions { get; }
    public UpdatesViewModel Updates { get; }
    public DiagnosticsViewModel Diagnostics { get; }
    public SettingsViewModel Settings { get; }
    public FirstRunWizardViewModel Wizard { get; }

    [ObservableProperty]
    private LauncherSection _activeSection = LauncherSection.Play;

    [ObservableProperty]
    private ViewModelBase _currentContent;

    [ObservableProperty]
    private string _activeRuntimeSummary;

    [ObservableProperty]
    private string _activeSectionTitle;

    [ObservableProperty]
    private string _themeToggleLabel;

    [ObservableProperty]
    private string _notificationsBadgeText;

    [ObservableProperty]
    private string _appVersionTag;

    [ObservableProperty]
    private bool _isSidebarCollapsed;

    [ObservableProperty]
    private bool _isNotificationsOpen;

    public double SidebarWidth => IsSidebarCollapsed ? 86.0 : 236.0;

    private bool _settingsLoaded;

    /// <summary>
    /// The one-time question about anonymous error reports: shown once the settings are loaded, while the user has not
    /// answered, and never over the setup wizard.
    /// </summary>
    public bool ShowErrorReportsPrompt => _settingsLoaded && _state.ErrorReportsEnabled is null && !Wizard.IsOpen;

    [RelayCommand]
    private void AllowErrorReports() => _state.UpdateErrorReportsEnabled(true);

    [RelayCommand]
    private void DeclineErrorReports() => _state.UpdateErrorReportsEnabled(false);

    public bool IsPlayActive => ActiveSection == LauncherSection.Play;
    public bool IsGraphicsActive => ActiveSection == LauncherSection.Graphics;
    public bool IsControlsActive => ActiveSection == LauncherSection.Controls;
    public bool IsRuntimeOptionsActive => ActiveSection == LauncherSection.RuntimeOptions;
    public bool IsUpdatesActive => ActiveSection == LauncherSection.Updates;
    public bool IsDiagnosticsActive => ActiveSection == LauncherSection.Diagnostics;
    public bool IsSettingsActive => ActiveSection == LauncherSection.Settings;

    partial void OnIsSidebarCollapsedChanged(bool value)
    {
        OnPropertyChanged(nameof(SidebarWidth));
    }

    partial void OnActiveSectionChanged(LauncherSection value)
    {
        IsNotificationsOpen = false;
        CurrentContent = value switch
        {
            LauncherSection.Graphics => Graphics,
            LauncherSection.Controls => Controls,
            LauncherSection.RuntimeOptions => RuntimeOptions,
            LauncherSection.Updates => Updates,
            LauncherSection.Diagnostics => Diagnostics,
            LauncherSection.Settings => Settings,
            _ => Play
        };

        OnPropertyChanged(nameof(IsPlayActive));
        OnPropertyChanged(nameof(IsGraphicsActive));
        OnPropertyChanged(nameof(IsControlsActive));
        OnPropertyChanged(nameof(IsRuntimeOptionsActive));
        OnPropertyChanged(nameof(IsUpdatesActive));
        OnPropertyChanged(nameof(IsDiagnosticsActive));
        OnPropertyChanged(nameof(IsSettingsActive));
        RefreshHeaderChrome();

        if (value == LauncherSection.RuntimeOptions)
        {
            _ = ActivateRuntimeOptionsSafeAsync();
        }

        if (value == LauncherSection.Updates && !Updates.HasFetchedReleases && !Updates.IsBusy)
        {
            _ = AutoFetchUpdatesSafeAsync();
        }
    }

    [RelayCommand]
    public void NavigateTo(LauncherSection section) => ActiveSection = section;

    private async Task ActivateRuntimeOptionsSafeAsync()
    {
        try
        {
            await RuntimeOptions.ActivateAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // The page shows what it could read; opening it must never break navigation.
        }
    }

    [RelayCommand]
    public void ToggleSidebar()
    {
        IsSidebarCollapsed = !IsSidebarCollapsed;
        _state.UpdateSidebarCollapsed(IsSidebarCollapsed, persist: true);
    }

    [RelayCommand]
    public void ToggleNotifications() => IsNotificationsOpen = !IsNotificationsOpen;

    [RelayCommand]
    public void ClickNotification(HomeNotificationItem? item)
    {
        IsNotificationsOpen = false;
        if (item is not null)
        {
            NavigateTo(item.TargetSection);
        }
    }

    [RelayCommand]
    public void ToggleTheme()
    {
        ThemeModePreference next = _state.ThemePreference == ThemeModePreference.Dark
            ? ThemeModePreference.Light
            : ThemeModePreference.Dark;

        Settings.ApplyTheme(next, persist: true);
        RefreshHeaderChrome();
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _state.LoadUserSettingsAsync(cancellationToken).ConfigureAwait(false);
        _settingsLoaded = true;
        OnPropertyChanged(nameof(ShowErrorReportsPrompt));
        await Settings.ReloadLocalesAsync(cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(_state.LocaleCode))
        {
            _localization.SetLocale(_state.LocaleCode);
        }

        IsSidebarCollapsed = _state.SidebarCollapsed;
        Settings.ApplyTheme(_state.ThemePreference, persist: false);

        await Play.VerifyInstallationsAsync(cancellationToken).ConfigureAwait(false);
        await _state.LoadLibraryAsync(cancellationToken).ConfigureAwait(false);
        await Updates.RefreshLocalStateAsync(cancellationToken).ConfigureAwait(false);
        await Play.RefreshInstallationsAsync(cancellationToken).ConfigureAwait(false);
        await Play.RefreshHardwareAsync(cancellationToken).ConfigureAwait(false);
        Play.RefreshDerivedState();
        RefreshHeaderChrome();

        if (FirstRunWizardPolicy.ShouldShow(
                _state.FirstRunWizardCompleted,
                hasGamePath: !string.IsNullOrWhiteSpace(_state.GameExecutablePath),
                hasActiveRuntime: _state.ActiveInstallation is not null || !string.IsNullOrWhiteSpace(_state.ActiveRuntimeTag)))
        {
            Wizard.Open();
        }

        await Play.RefreshHomeFeedAsync(cancellationToken).ConfigureAwait(false);
        await Play.Saves.RefreshAsync(cancellationToken).ConfigureAwait(false);
        RefreshHeaderChrome();
    }

    private async Task AutoFetchUpdatesSafeAsync()
    {
        try
        {
            await Updates.CheckForUpdatesAsync().ConfigureAwait(false);
        }
        catch
        {
            // Offline or rate-limited fetch failures should surface cleanly inside UpdatesViewModel.StatusMessage.
        }
    }

    private void RefreshHeaderChrome()
    {
        string? label = _state.ActiveInstallation?.DisplayName ?? _state.ActiveRuntimeTag;
        string? runtimeName = _state.ActiveInstallation is { } installation
            ? _state.RuntimeCatalog?.Find(installation.RuntimeId)?.BadgeShort ?? installation.RuntimeId
            : null;
        if (string.IsNullOrWhiteSpace(label))
        {
            ActiveRuntimeSummary = _localization.Translate("header.runtime_none");
        }
        else if (runtimeName is not null && !label.Contains(runtimeName, StringComparison.OrdinalIgnoreCase))
        {
            // Two runtimes can share a tag (v1.3.0): the name says which one will start.
            ActiveRuntimeSummary = _localization.Translate(
                "header.runtime_active_named",
                new Dictionary<string, string> { ["runtime"] = runtimeName, ["tag"] = label });
        }
        else
        {
            ActiveRuntimeSummary = _localization.Translate(
                "header.runtime_active",
                new Dictionary<string, string> { ["tag"] = label });
        }

        string sectionKey = ActiveSection switch
        {
            LauncherSection.Graphics => "nav.graphics",
            LauncherSection.Controls => "nav.controls",
            LauncherSection.RuntimeOptions => "nav.runtime_options",
            LauncherSection.Updates => "nav.updates",
            LauncherSection.Diagnostics => "nav.diagnostics",
            LauncherSection.Settings => "nav.settings",
            _ => "nav.play"
        };
        ActiveSectionTitle = _localization.Translate(sectionKey);

        ThemeToggleLabel = _state.ThemePreference switch
        {
            ThemeModePreference.Light => _localization.Translate("header.theme_light_label"),
            ThemeModePreference.System => _localization.Translate("header.theme_system_label"),
            _ => _localization.Translate("header.theme_dark_label")
        };

        AppVersionTag = _localization.Translate(
            "app.version_tag",
            new Dictionary<string, string> { ["version"] = UpdatesViewModel.CurrentAppVersion.ToString(3) });

        int count = Play.NotificationCount;
        NotificationsBadgeText = count > 0
            ? _localization.Translate(
                "header.notifications_badge",
                new Dictionary<string, string> { ["count"] = count.ToString(CultureInfo.InvariantCulture) })
            : _localization.Translate("header.notifications_clear");
    }
}
