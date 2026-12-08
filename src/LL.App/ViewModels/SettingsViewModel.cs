using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LL.App.Services;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Localization;
using LL.Infrastructure.System;

namespace LL.App.ViewModels;

public sealed record LocaleOption(string Code, string DisplayLabel);

public sealed record ThemeOption(AppThemePreference Preference, string LocalizationKey, string DisplayName);

/// <summary>
/// ViewModel for launcher language selection (external <c>locales/*.json</c>), theme switching, and workspace paths.
/// </summary>
public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly ILocalizationService _localization;
    private readonly ILocaleLoader _localeLoader;
    private readonly IPlatformShell _platformShell;
    private readonly LauncherStateStore _state;
    private readonly WorkspacePaths _paths;
    private bool _isSyncing;

    public SettingsViewModel(
        ILocalizationService localization,
        ILocaleLoader localeLoader,
        IPlatformShell platformShell,
        LauncherStateStore state,
        WorkspacePaths paths)
    {
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(localeLoader);
        ArgumentNullException.ThrowIfNull(platformShell);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(paths);

        _localization = localization;
        _localeLoader = localeLoader;
        _platformShell = platformShell;
        _state = state;
        _paths = paths;

        _workspaceDirectory = paths.WorkspaceDirectory;
        _compatibilityWrapperPath = state.CompatibilityWrapperPath;

        ThemeOptions = [];
        RefreshThemeOptions();

        _localization.CurrentLocaleChanged += (_, _) =>
        {
            RefreshLocaleOptions();
            RefreshThemeOptions();
        };
        RefreshLocaleOptions();
    }

    public ObservableCollection<LocaleOption> LocaleOptions { get; } = [];

    public ObservableCollection<ThemeOption> ThemeOptions { get; }

    [ObservableProperty]
    private LocaleOption? _selectedLocale;

    [ObservableProperty]
    private ThemeOption? _selectedTheme;

    [ObservableProperty]
    private string _workspaceDirectory;

    [ObservableProperty]
    private string _compatibilityWrapperPath;

    partial void OnSelectedLocaleChanged(LocaleOption? value)
    {
        if (_isSyncing || value is null)
        {
            return;
        }

        _localization.SetLocale(value.Code);
    }

    partial void OnSelectedThemeChanged(ThemeOption? value)
    {
        if (_isSyncing || value is null)
        {
            return;
        }

        ApplyTheme(value.Preference);
    }

    partial void OnCompatibilityWrapperPathChanged(string value)
    {
        _state.CompatibilityWrapperPath = value ?? string.Empty;
    }

    public void ApplyTheme(AppThemePreference preference)
    {
        _state.ThemePreference = preference;
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeVariant = preference switch
            {
                AppThemePreference.Dark => ThemeVariant.Dark,
                AppThemePreference.Light => ThemeVariant.Light,
                _ => ThemeVariant.Default
            };
        }
    }

    [RelayCommand]
    public async Task ReloadLocalesAsync(CancellationToken cancellationToken = default)
    {
        Result<IReadOnlyList<LocaleCatalog>> loaded = await _localeLoader.LoadAllAsync(cancellationToken).ConfigureAwait(false);
        if (loaded.IsSuccess && loaded.Value.Count > 0)
        {
            _localization.LoadCatalogs(loaded.Value);
        }
    }

    [RelayCommand]
    public Task OpenWorkspaceAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_paths.WorkspaceDirectory);
        return _platformShell.RevealPathAsync(_paths.WorkspaceDirectory, cancellationToken);
    }

    [RelayCommand]
    public Task OpenLarpRepoAsync(CancellationToken cancellationToken = default) =>
        _platformShell.OpenUrlAsync("https://github.com/iceboerg00/larp-amd", cancellationToken);

    private void RefreshLocaleOptions()
    {
        _isSyncing = true;
        try
        {
            LocaleOptions.Clear();
            foreach (LocaleDescriptor desc in _localization.AvailableLocales)
            {
                LocaleCoverage cov = _localization.GetCoverage(desc.Code);
                string label = cov.Percentage < 100.0
                    ? _localization.Translate(
                        "settings.coverage_format",
                        new Dictionary<string, string>
                        {
                            ["nativeName"] = desc.NativeName,
                            ["percentage"] = cov.Percentage.ToString("0.#", CultureInfo.InvariantCulture)
                        })
                    : desc.NativeName;

                LocaleOptions.Add(new LocaleOption(desc.Code, label));
            }

            SelectedLocale = LocaleOptions.FirstOrDefault(
                o => string.Equals(o.Code, _localization.CurrentLocaleCode, StringComparison.OrdinalIgnoreCase))
                ?? LocaleOptions.FirstOrDefault();
        }
        finally
        {
            _isSyncing = false;
        }
    }

    private void RefreshThemeOptions()
    {
        _isSyncing = true;
        try
        {
            ThemeOptions.Clear();
            ThemeOptions.Add(new ThemeOption(AppThemePreference.System, "settings.theme_system", _localization.Translate("settings.theme_system")));
            ThemeOptions.Add(new ThemeOption(AppThemePreference.Dark, "settings.theme_dark", _localization.Translate("settings.theme_dark")));
            ThemeOptions.Add(new ThemeOption(AppThemePreference.Light, "settings.theme_light", _localization.Translate("settings.theme_light")));

            SelectedTheme = ThemeOptions.FirstOrDefault(t => t.Preference == _state.ThemePreference)
                ?? ThemeOptions.FirstOrDefault();
        }
        finally
        {
            _isSyncing = false;
        }
    }
}
