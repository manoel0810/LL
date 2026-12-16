using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LL.App.Services;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Diagnostics;
using LL.Core.Localization;
using LL.Core.Runtimes;
using LL.Infrastructure.Diagnostics;
using LL.Infrastructure.System;

namespace LL.App.ViewModels;

public sealed record LocaleOption(string Code, string DisplayLabel);

public sealed record ThemeOption(ThemeModePreference Preference, string LocalizationKey, string DisplayName);

/// <summary>A runtime of the catalog as listed in Settings: where it comes from, which channels it offers and its project page.</summary>
public sealed record RuntimeCatalogEntry(
    string DisplayName,
    string Id,
    bool IsBuiltIn,
    string OriginLabel,
    string ChannelsText,
    bool IsExperimental = false,
    string SourceText = "",
    string? ProjectUrl = null,
    bool IsDown = false)
{
    public bool HasProjectUrl => !string.IsNullOrWhiteSpace(ProjectUrl);
}

/// <summary>
/// ViewModel for launcher language selection (external <c>locales/*.json</c>), persistent theme switching, and workspace paths.
/// </summary>
public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly ILocalizationService _localization;
    private readonly ILocaleLoader _localeLoader;
    private readonly IPlatformShell _platformShell;
    private readonly LauncherStateStore _state;
    private readonly WorkspacePaths _paths;
    private readonly IWorkspaceResetService? _reset;
    private readonly IAppShutdown? _shutdown;
    private readonly IRuntimeCatalogSyncService? _catalogSync;
    private bool _isSyncing;

    /// <summary>Raised when the user asks to run the setup wizard again from Settings.</summary>
    public event EventHandler? SetupWizardRequested;

    [RelayCommand]
    public void OpenSetupWizard() => SetupWizardRequested?.Invoke(this, EventArgs.Empty);

    public SettingsViewModel(
        ILocalizationService localization,
        ILocaleLoader localeLoader,
        IPlatformShell platformShell,
        LauncherStateStore state,
        WorkspacePaths paths,
        IWorkspaceResetService? reset = null,
        IAppShutdown? shutdown = null,
        IRuntimeCatalogSyncService? catalogSync = null)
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
        _reset = reset;
        _shutdown = shutdown;
        _catalogSync = catalogSync;

        _workspaceDirectory = paths.WorkspaceDirectory;
        _compatibilityWrapperPath = state.CompatibilityWrapperPath;
        _errorReportsEnabled = state.ErrorReportsEnabled == true;

        ThemeOptions = [];
        RefreshThemeOptions();

        _state.StateChanged += (_, _) => SyncFromState();
        _state.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LauncherStateStore.IsGameRunning))
            {
                OnUiThread(RefreshResetState);
            }
        };
        _localization.CurrentLocaleChanged += (_, _) =>
        {
            RefreshLocaleOptions();
            RefreshThemeOptions();
            RefreshRuntimeCatalog();
        };
        RefreshLocaleOptions();
        RefreshRuntimeCatalog();
    }

    // ---- Reset: a clean install that keeps only the saves and their backups ----

    [ObservableProperty]
    private bool _isResetDialogOpen;

    /// <summary>The user ticked that they understand what goes; the reset button stays off until then.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmResetCommand))]
    private bool _resetUnderstood;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmResetCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenResetDialogCommand))]
    private bool _isResetting;

    [ObservableProperty]
    private string _resetStatus = string.Empty;

    public bool HasResetStatus => ResetStatus.Length > 0;

    public bool IsResetBlockedByGame => _state.IsGameRunning;

    partial void OnResetStatusChanged(string value) => OnPropertyChanged(nameof(HasResetStatus));

    private bool CanOpenReset() => _reset is not null && !IsResetting;

    private bool CanConfirmReset() => ResetUnderstood && !IsResetting && !_state.IsGameRunning && _reset is not null;

    [RelayCommand(CanExecute = nameof(CanOpenReset))]
    private void OpenResetDialog()
    {
        ResetUnderstood = false;
        ResetStatus = string.Empty;
        IsResetDialogOpen = true;
        RefreshResetState();
    }

    [RelayCommand]
    private void CancelReset()
    {
        if (!IsResetting)
        {
            IsResetDialogOpen = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanConfirmReset))]
    private async Task ConfirmResetAsync(CancellationToken cancellationToken)
    {
        if (_reset is null)
        {
            return;
        }

        IsResetting = true;
        ResetStatus = _localization.Translate("settings.reset_working");
        try
        {
            Result requested = await _reset.RequestAsync(cancellationToken).ConfigureAwait(true);
            if (requested.IsFailure)
            {
                ResetStatus = _localization.Translate("settings.reset_failed", new Dictionary<string, string> { ["reason"] = requested.Error!.Message });
                return;
            }

            ResetStatus = _localization.Translate("settings.reset_restarting");
            Result restarted = _reset.StartNewInstance();
            if (restarted.IsFailure)
            {
                // The reset still runs at the next start; say so instead of closing.
                ResetStatus = _localization.Translate("settings.reset_restart_manually", new Dictionary<string, string> { ["reason"] = restarted.Error!.Message });
                return;
            }

            _shutdown?.RequestShutdown();
        }
        finally
        {
            IsResetting = false;
        }
    }

    private void RefreshResetState()
    {
        OnPropertyChanged(nameof(IsResetBlockedByGame));
        ConfirmResetCommand.NotifyCanExecuteChanged();
    }

    private static void OnUiThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }

    public ObservableCollection<RuntimeCatalogEntry> CatalogRuntimes { get; } = [];

    /// <summary>Catalog files that could not be used (file path and parser message, shown as they are).</summary>
    public ObservableCollection<RuntimeCatalogIssue> CatalogIssues { get; } = [];

    public bool HasCatalogIssues => CatalogIssues.Count > 0;

    public string UserCatalogDirectory => _paths.UserRuntimeCatalogDirectory;

    [ObservableProperty]
    private string _catalogStatus = string.Empty;

    [ObservableProperty]
    private bool _isSyncingCatalog;

    /// <summary>Fetches updated runtime manifests from the online catalog repository and reloads the catalog.</summary>
    [RelayCommand]
    public async Task SyncRuntimeCatalogAsync(CancellationToken cancellationToken = default)
    {
        if (_catalogSync is null || IsSyncingCatalog)
        {
            return;
        }

        IsSyncingCatalog = true;
        CatalogStatus = _localization.Translate("settings.catalog_syncing");
        try
        {
            Result<RuntimeCatalogSyncOutcome> result = await _catalogSync.SyncAsync(cancellationToken).ConfigureAwait(true);
            if (result.IsFailure)
            {
                CatalogStatus = _localization.Translate(
                    "settings.catalog_sync_failed",
                    new Dictionary<string, string> { ["reason"] = result.Error?.Message ?? string.Empty });
                return;
            }

            await _state.ReloadRuntimeCatalogAsync(cancellationToken).ConfigureAwait(true);
            RefreshRuntimeCatalog();
            CatalogStatus = _localization.Translate(
                "settings.catalog_synced",
                new Dictionary<string, string>
                {
                    ["updated"] = result.Value.UpdatedFiles.ToString(CultureInfo.InvariantCulture),
                    ["count"] = CatalogRuntimes.Count.ToString(CultureInfo.InvariantCulture)
                });
        }
        finally
        {
            IsSyncingCatalog = false;
        }
    }

    /// <summary>Reads the catalog folders again, e.g. after the user drops a fork's manifest into the user folder.</summary>
    [RelayCommand]
    public async Task ReloadRuntimeCatalogAsync(CancellationToken cancellationToken = default)
    {
        await _state.ReloadRuntimeCatalogAsync(cancellationToken).ConfigureAwait(true);
        RefreshRuntimeCatalog();
        CatalogStatus = _localization.Translate(
            HasCatalogIssues ? "settings.catalog_reloaded_issues" : "settings.catalog_reloaded",
            new Dictionary<string, string>
            {
                ["count"] = CatalogRuntimes.Count.ToString(CultureInfo.InvariantCulture),
                ["issues"] = CatalogIssues.Count.ToString(CultureInfo.InvariantCulture)
            });
    }

    [RelayCommand]
    public Task OpenRuntimeCatalogFolderAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_paths.UserRuntimeCatalogDirectory);
        return _platformShell.RevealPathAsync(_paths.UserRuntimeCatalogDirectory, cancellationToken);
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

        if (_localization.SetLocale(value.Code))
        {
            _state.UpdateLocalePreference(value.Code);
        }
    }

    partial void OnSelectedThemeChanged(ThemeOption? value)
    {
        if (_isSyncing || value is null)
        {
            return;
        }

        ApplyTheme(value.Preference);
    }

    /// <summary>The Settings switch for anonymous error reports (off while the user has not answered).</summary>
    [ObservableProperty]
    private bool _errorReportsEnabled;

    [ObservableProperty]
    private bool _isErrorReportPreviewOpen;

    /// <summary>What every report carries, with today's values, for "what is sent".</summary>
    public ObservableCollection<KeyValuePair<string, string>> ErrorReportFields { get; } = [];

    partial void OnErrorReportsEnabledChanged(bool value)
    {
        if (!_isSyncing && _state.ErrorReportsEnabled != value)
        {
            _state.UpdateErrorReportsEnabled(value);
        }
    }

    [RelayCommand]
    private void ToggleErrorReportPreview()
    {
        if (!IsErrorReportPreviewOpen)
        {
            ErrorReportFields.Clear();
            ErrorReportContext context = ErrorReportContext.From(
                ErrorReportingOptions.CurrentAppVersion(), RuntimeInformation.OSDescription, _state.Hardware, _state.ActiveInstallation);
            foreach (KeyValuePair<string, string> field in ErrorReportPreview.Fields(context))
            {
                ErrorReportFields.Add(field);
            }
        }

        IsErrorReportPreviewOpen = !IsErrorReportPreviewOpen;
    }

    partial void OnCompatibilityWrapperPathChanged(string value)
    {
        if (_isSyncing)
        {
            return;
        }

        _state.UpdateCompatibilityWrapperPath(value);
    }

    public void ApplyTheme(ThemeModePreference preference, bool persist = true)
    {
        _state.UpdateThemePreference(preference, persist);
        if (Application.Current is { } app)
        {
            ThemeVariant variant = ToThemeVariant(preference);

            if (Dispatcher.UIThread.CheckAccess())
            {
                app.RequestedThemeVariant = variant;
            }
            else
            {
                Dispatcher.UIThread.Post(() => app.RequestedThemeVariant = variant);
            }
        }
    }

    public static ThemeVariant ToThemeVariant(ThemeModePreference preference) => preference switch
    {
        ThemeModePreference.Dark => ThemeVariant.Dark,
        ThemeModePreference.Light => ThemeVariant.Light,
        _ => ThemeVariant.Default
    };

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

    /// <summary>Opens a catalog runtime's project page (its homepage, or its GitHub repository).</summary>
    [RelayCommand]
    public Task OpenRuntimeProjectAsync(RuntimeCatalogEntry? entry, CancellationToken cancellationToken = default) =>
        entry?.ProjectUrl is { Length: > 0 } url ? _platformShell.OpenUrlAsync(url, cancellationToken) : Task.CompletedTask;

    /// <summary>Wine/Proton/CrossOver only matter when larp.exe runs outside Windows.</summary>
    public static bool IsCompatibilityWrapperRelevant => !OperatingSystem.IsWindows();

    public static string? ProjectUrlOf(RuntimeSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!string.IsNullOrWhiteSpace(source.HomepageUrl))
        {
            return source.HomepageUrl;
        }

        if (source.Owner.Length == 0 || source.Repository.Length == 0)
        {
            return source.BaseUrl?.ToString();
        }

        return source.Kind == RuntimeSourceKind.GitHub
            ? $"https://github.com/{source.Owner}/{source.Repository}"
            : source.BaseUrl is { } baseUrl ? $"{baseUrl.ToString().TrimEnd('/')}/{source.Owner}/{source.Repository}" : null;
    }

    private void RefreshRuntimeCatalog()
    {
        IReadOnlyList<RuntimeManifest> runtimes = _state.RuntimeCatalog?.Runtimes ?? [];
        CatalogRuntimes.Clear();
        foreach (RuntimeManifest runtime in runtimes)
        {
            CatalogRuntimes.Add(new RuntimeCatalogEntry(
                runtime.DisplayName,
                runtime.Id,
                runtime.IsBuiltIn,
                _localization.Translate(runtime.IsBuiltIn ? "settings.catalog_builtin" : "settings.catalog_user"),
                string.Join(", ", runtime.Channels.Select(c => RuntimeText.Channel(_localization, c))),
                runtime.IsExperimental,
                $"{runtime.Source.Owner}/{runtime.Source.Repository}",
                ProjectUrlOf(runtime.Source),
                runtime.IsDown));
        }

        CatalogIssues.Clear();
        foreach (RuntimeCatalogIssue issue in _state.RuntimeCatalogIssues)
        {
            CatalogIssues.Add(issue);
        }

        OnPropertyChanged(nameof(HasCatalogIssues));
    }

    private void SyncFromState()
    {
        if (CatalogRuntimes.Count != (_state.RuntimeCatalog?.Runtimes.Count ?? 0) || CatalogIssues.Count != _state.RuntimeCatalogIssues.Count)
        {
            RefreshRuntimeCatalog();
        }

        _isSyncing = true;
        try
        {
            if (!string.Equals(CompatibilityWrapperPath, _state.CompatibilityWrapperPath, StringComparison.Ordinal))
            {
                CompatibilityWrapperPath = _state.CompatibilityWrapperPath;
            }

            SelectedTheme = ThemeOptions.FirstOrDefault(t => t.Preference == _state.ThemePreference)
                ?? ThemeOptions.FirstOrDefault();
            ErrorReportsEnabled = _state.ErrorReportsEnabled == true;
        }
        finally
        {
            _isSyncing = false;
        }
    }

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
            ThemeOptions.Add(new ThemeOption(ThemeModePreference.System, "settings.theme_system", _localization.Translate("settings.theme_system")));
            ThemeOptions.Add(new ThemeOption(ThemeModePreference.Dark, "settings.theme_dark", _localization.Translate("settings.theme_dark")));
            ThemeOptions.Add(new ThemeOption(ThemeModePreference.Light, "settings.theme_light", _localization.Translate("settings.theme_light")));

            SelectedTheme = ThemeOptions.FirstOrDefault(t => t.Preference == _state.ThemePreference)
                ?? ThemeOptions.FirstOrDefault();
        }
        finally
        {
            _isSyncing = false;
        }
    }
}
