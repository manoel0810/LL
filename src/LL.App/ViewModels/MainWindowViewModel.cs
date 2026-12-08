using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LL.App.Services;
using LL.Core.Localization;

namespace LL.App.ViewModels;

public enum LauncherSection
{
    Play = 0,
    Graphics = 1,
    Controls = 2,
    Updates = 3,
    Diagnostics = 4,
    Settings = 5
}

/// <summary>
/// Root shell ViewModel orchestrating top-level navigation, active runtime pill, and startup initialization.
/// </summary>
public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly ILocalizationService _localization;
    private readonly LauncherStateStore _state;

    public MainWindowViewModel(
        PlayViewModel play,
        GraphicsViewModel graphics,
        ControlsViewModel controls,
        UpdatesViewModel updates,
        DiagnosticsViewModel diagnostics,
        SettingsViewModel settings,
        ILocalizationService localization,
        LauncherStateStore state)
    {
        ArgumentNullException.ThrowIfNull(play);
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentNullException.ThrowIfNull(controls);
        ArgumentNullException.ThrowIfNull(updates);
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(state);

        Play = play;
        Graphics = graphics;
        Controls = controls;
        Updates = updates;
        Diagnostics = diagnostics;
        Settings = settings;
        _localization = localization;
        _state = state;

        _currentContent = Play;
        _activeRuntimeSummary = string.Empty;

        _state.StateChanged += (_, _) => RefreshRuntimeBadge();
        _localization.CurrentLocaleChanged += (_, _) => RefreshRuntimeBadge();
        RefreshRuntimeBadge();
    }

    public PlayViewModel Play { get; }
    public GraphicsViewModel Graphics { get; }
    public ControlsViewModel Controls { get; }
    public UpdatesViewModel Updates { get; }
    public DiagnosticsViewModel Diagnostics { get; }
    public SettingsViewModel Settings { get; }

    [ObservableProperty]
    private LauncherSection _activeSection = LauncherSection.Play;

    [ObservableProperty]
    private ViewModelBase _currentContent;

    [ObservableProperty]
    private string _activeRuntimeSummary;

    public bool IsPlayActive => ActiveSection == LauncherSection.Play;
    public bool IsGraphicsActive => ActiveSection == LauncherSection.Graphics;
    public bool IsControlsActive => ActiveSection == LauncherSection.Controls;
    public bool IsUpdatesActive => ActiveSection == LauncherSection.Updates;
    public bool IsDiagnosticsActive => ActiveSection == LauncherSection.Diagnostics;
    public bool IsSettingsActive => ActiveSection == LauncherSection.Settings;

    partial void OnActiveSectionChanged(LauncherSection value)
    {
        CurrentContent = value switch
        {
            LauncherSection.Graphics => Graphics,
            LauncherSection.Controls => Controls,
            LauncherSection.Updates => Updates,
            LauncherSection.Diagnostics => Diagnostics,
            LauncherSection.Settings => Settings,
            _ => Play
        };

        OnPropertyChanged(nameof(IsPlayActive));
        OnPropertyChanged(nameof(IsGraphicsActive));
        OnPropertyChanged(nameof(IsControlsActive));
        OnPropertyChanged(nameof(IsUpdatesActive));
        OnPropertyChanged(nameof(IsDiagnosticsActive));
        OnPropertyChanged(nameof(IsSettingsActive));
    }

    [RelayCommand]
    public void NavigateTo(LauncherSection section) => ActiveSection = section;

    [RelayCommand]
    public void ToggleTheme()
    {
        AppThemePreference next = _state.ThemePreference == AppThemePreference.Dark
            ? AppThemePreference.Light
            : AppThemePreference.Dark;

        Settings.ApplyTheme(next);
        ThemeOption? matching = Settings.ThemeOptions.FirstOrDefault(t => t.Preference == next);
        if (matching is not null)
        {
            Settings.SelectedTheme = matching;
        }
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await Settings.ReloadLocalesAsync(cancellationToken).ConfigureAwait(false);
        await _state.LoadLibraryAsync(cancellationToken).ConfigureAwait(false);
        await Updates.RefreshLocalStateAsync(cancellationToken).ConfigureAwait(false);
        await Play.RefreshInstallationsAsync(cancellationToken).ConfigureAwait(false);
        await Play.RefreshHardwareAsync(cancellationToken).ConfigureAwait(false);
        Play.RefreshDerivedState();
    }

    private void RefreshRuntimeBadge()
    {
        string? label = _state.ActiveInstallation?.DisplayName ?? _state.ActiveRuntimeTag;
        ActiveRuntimeSummary = string.IsNullOrWhiteSpace(label)
            ? _localization.Translate("header.runtime_none")
            : _localization.Translate(
                "header.runtime_active",
                new Dictionary<string, string> { ["tag"] = label });
    }
}
