using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Diagnostics;
using LL.Core.Hardware;
using LL.Core.Runtimes;
using LL.Core.Security;
using LL.Core.Updates;
using LL.Infrastructure.System;

namespace LL.App.Services;

/// <summary>
/// Central reactive state store shared across ViewModels during the desktop session,
/// persisting user preferences across restarts via <see cref="IUserSettingsStore"/>.
/// </summary>
public sealed partial class LauncherStateStore : ObservableObject, IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly IConfigSerializer _configSerializer;
    private readonly IUserSettingsStore _userSettingsStore;
    private readonly WorkspacePaths _paths;
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private readonly IRuntimeCatalogService? _runtimeCatalog;
    private readonly RuntimeAdapterRegistry _runtimeAdapters;
    private RuntimeCatalog? _catalogSnapshot;
    private bool _suppressAutoSave;

    // Last settings read from disk: saving starts from it so fields this store does not edit (runtime
    // preferences, per-runtime profiles, newer fields) are written back unchanged.
    private UserSettings _loadedSettings = UserSettings.Default;

    private readonly IRuntimeConfigStore? _configStore;

    public LauncherStateStore(
        IConfigSerializer configSerializer,
        IUserSettingsStore userSettingsStore,
        WorkspacePaths paths,
        IRuntimeCatalogService? runtimeCatalog = null,
        RuntimeAdapterRegistry? runtimeAdapters = null,
        IRuntimeConfigStore? configStore = null)
    {
        ArgumentNullException.ThrowIfNull(configSerializer);
        ArgumentNullException.ThrowIfNull(userSettingsStore);
        ArgumentNullException.ThrowIfNull(paths);

        _configSerializer = configSerializer;
        _userSettingsStore = userSettingsStore;
        _paths = paths;
        _runtimeCatalog = runtimeCatalog;
        _runtimeAdapters = runtimeAdapters ?? RuntimeAdapterRegistry.CreateDefault();
        _configStore = configStore;
    }

    [ObservableProperty]
    private LaunchProfile _profile = LaunchProfile.Default;

    /// <summary>True while LL's game session runs (Play sets it); a reset waits for it to end.</summary>
    [ObservableProperty]
    private bool _isGameRunning;

    [ObservableProperty]
    private HardwareProfile? _hardware;

    [ObservableProperty]
    private string _gameExecutablePath = string.Empty;

    [ObservableProperty]
    private string? _activeRuntimeTag;

    [ObservableProperty]
    private LocalLarpInstallation? _activeInstallation;

    [ObservableProperty]
    private ThemeModePreference _themePreference = ThemeModePreference.Dark;

    [ObservableProperty]
    private string _localeCode = "pt-BR";

    [ObservableProperty]
    private string _compatibilityWrapperPath = string.Empty;

    [ObservableProperty]
    private bool _sidebarCollapsed;


    [ObservableProperty]
    private bool _firstRunWizardCompleted;

    [ObservableProperty]
    private bool _beyoundLarpNoticeDismissed;

    /// <summary>Anonymous error reports: null until the user answers (nothing is sent before), then their choice.</summary>
    [ObservableProperty]
    private bool? _errorReportsEnabled;

    /// <summary>Unknown-source title executables (by SHA-256) the user chose to trust; persisted in user settings.</summary>
    public IReadOnlyList<string> TrustedTitleSha256 { get; private set; } = [];

    [ObservableProperty]
    private CrashAdvice? _lastCrashAdvice;

    [ObservableProperty]
    private GameIntegrityReport? _lastGameIntegrityReport;

    public IReadOnlyList<GameLibraryEntry> GameLibrary { get; private set; } = [];

    public event EventHandler? StateChanged;

    public event EventHandler? InstallationsChanged;

    public async Task LoadUserSettingsAsync(CancellationToken cancellationToken = default)
    {
        _suppressAutoSave = true;
        try
        {
            Result<UserSettings> result = await _userSettingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                // Before 0.7 a stored lightbar "off" meant the game's own light on LarpCity runtimes.
                RuntimeCatalog? catalog = _runtimeCatalog is null
                    ? null
                    : (await _runtimeCatalog.GetCatalogAsync(cancellationToken).ConfigureAwait(false)).Catalog;
                UserSettings s = result.Value.MigrateLightbar(id =>
                    catalog?.Find(id) is { } manifest
                        ? manifest.AdapterFamily == RuntimeAdapterFamily.LarpCity
                        : id is RuntimeIds.LarpCity or RuntimeIds.LarpCityNeo or RuntimeIds.MiniXS);
                _loadedSettings = s;
                ThemePreference = s.Theme;
                LocaleCode = string.IsNullOrWhiteSpace(s.LocaleCode) ? "pt-BR" : s.LocaleCode;
                GameExecutablePath = s.GameExecutablePath ?? string.Empty;
                CompatibilityWrapperPath = s.CompatibilityWrapperPath ?? string.Empty;
                SidebarCollapsed = s.SidebarCollapsed;
                FirstRunWizardCompleted = s.FirstRunWizardCompleted;
                BeyoundLarpNoticeDismissed = s.BeyoundLarpNoticeDismissed;
                ErrorReportsEnabled = s.ErrorReportsEnabled;
                TrustedTitleSha256 = s.TrustedTitleSha256 ?? [];
                LastGameIntegrityReport = s.LastGameIntegrityReport;
                Profile = s.ResolveProfile(ActiveRuntimeId) ?? LaunchProfile.Default;
            }

            await EnsureRuntimeCatalogAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _suppressAutoSave = false;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<Result> SaveUserSettingsAsync(CancellationToken cancellationToken = default)
    {
        await _saveLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            UserSettings snapshot = (_loadedSettings with
            {
                Theme = ThemePreference,
                LocaleCode = LocaleCode,
                GameExecutablePath = GameExecutablePath,
                CompatibilityWrapperPath = CompatibilityWrapperPath,
                SidebarCollapsed = SidebarCollapsed,
                FirstRunWizardCompleted = FirstRunWizardCompleted,
                BeyoundLarpNoticeDismissed = BeyoundLarpNoticeDismissed,
                ErrorReportsEnabled = ErrorReportsEnabled,
                TrustedTitleSha256 = TrustedTitleSha256,
                LastGameIntegrityReport = LastGameIntegrityReport
            }).WithProfile(ActiveRuntimeId, Profile);

            return await _userSettingsStore.SaveAsync(snapshot, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _saveLock.Release();
        }
    }

    /// <summary>Remembers that the user trusts the title executable with this SHA-256 (no-op if already trusted).</summary>
    public void TrustTitleSha256(string sha256)
    {
        string normalized = LL.Core.Security.TitleExecutableIntegrity.Normalize(sha256);
        if (normalized.Length == 0 || TrustedTitleSha256.Contains(normalized, StringComparer.Ordinal))
        {
            return;
        }

        TrustedTitleSha256 = [.. TrustedTitleSha256, normalized];
        TriggerAutoSave();
    }

    /// <summary>Runtime of the active installation (<c>larp-amd</c> when none is active): the profile being edited belongs to it.</summary>
    public string ActiveRuntimeId => ActiveInstallation?.RuntimeId ?? RuntimeIds.LarpAmd;

    /// <summary>The loaded runtime catalog (bundled + user folder); null until loaded or without a catalog service.</summary>
    public RuntimeCatalog? RuntimeCatalog => _catalogSnapshot;

    /// <summary>Catalog files that were skipped on the last load (broken JSON, wrong name, too large).</summary>
    public IReadOnlyList<RuntimeCatalogIssue> RuntimeCatalogIssues { get; private set; } = [];

    /// <summary>Runtime last chosen in Updates or the wizard.</summary>
    public string PreferredRuntimeId => _loadedSettings.PreferredRuntimeId;

    /// <summary>Channel chosen for a runtime; null means "recommended for this hardware".</summary>
    public string? PreferredChannelFor(string runtimeId) =>
        _loadedSettings.PreferredChannelByRuntime.TryGetValue(runtimeId, out string? channel) ? channel : null;

    public bool IncludePrereleasesFor(string runtimeId) =>
        _loadedSettings.IncludePrereleasesByRuntime.TryGetValue(runtimeId, out bool include) && include;

    /// <summary>Remembers the runtime, channel (null = automatic) and release-candidate choice made in Updates.</summary>
    public void UpdateRuntimePreferences(string runtimeId, string? channelId, bool includePrereleases)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeId);

        Dictionary<string, string> channels = new(_loadedSettings.PreferredChannelByRuntime, StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(channelId))
        {
            channels.Remove(runtimeId);
        }
        else
        {
            channels[runtimeId] = channelId;
        }

        Dictionary<string, bool> prereleases = new(_loadedSettings.IncludePrereleasesByRuntime, StringComparer.OrdinalIgnoreCase)
        {
            [runtimeId] = includePrereleases
        };

        _loadedSettings = _loadedSettings with
        {
            PreferredRuntimeId = runtimeId,
            PreferredChannelByRuntime = channels,
            IncludePrereleasesByRuntime = prereleases
        };
        TriggerAutoSave();
    }

    /// <summary>Reads the catalog folders again (after the user added or edited a runtime file).</summary>
    public async Task<RuntimeCatalogLoadReport?> ReloadRuntimeCatalogAsync(CancellationToken cancellationToken = default)
    {
        if (_runtimeCatalog is null)
        {
            return null;
        }

        RuntimeCatalogLoadReport report = await _runtimeCatalog.ReloadAsync(cancellationToken).ConfigureAwait(false);
        _catalogSnapshot = report.Catalog;
        RuntimeCatalogIssues = report.Issues;
        StateChanged?.Invoke(this, EventArgs.Empty);
        return report;
    }

    /// <summary>Stores the edited profile for the active installation's runtime (each runtime keeps its own).</summary>
    public void UpdateProfile(LaunchProfile updated)
    {
        ArgumentNullException.ThrowIfNull(updated);
        Profile = updated;
        _loadedSettings = _loadedSettings.WithProfile(ActiveRuntimeId, updated);
        StateChanged?.Invoke(this, EventArgs.Empty);
        TriggerAutoSave();
    }

    public void UpdateHardware(HardwareProfile hardware)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        Hardware = hardware;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateGameExecutablePath(string path)
    {
        GameExecutablePath = path ?? string.Empty;
        StateChanged?.Invoke(this, EventArgs.Empty);
        TriggerAutoSave();
    }

    public void UpdateGameIntegrityReport(GameIntegrityReport? report)
    {
        LastGameIntegrityReport = report;
        StateChanged?.Invoke(this, EventArgs.Empty);
        TriggerAutoSave();
    }

    public void UpdateThemePreference(ThemeModePreference theme, bool persist = true)
    {
        ThemePreference = theme;
        StateChanged?.Invoke(this, EventArgs.Empty);
        if (persist)
        {
            TriggerAutoSave();
        }
    }

    public void UpdateLocalePreference(string localeCode, bool persist = true)
    {
        if (!string.IsNullOrWhiteSpace(localeCode))
        {
            LocaleCode = localeCode.Trim();
            StateChanged?.Invoke(this, EventArgs.Empty);
            if (persist)
            {
                TriggerAutoSave();
            }
        }
    }

    public void UpdateCompatibilityWrapperPath(string path)
    {
        CompatibilityWrapperPath = path ?? string.Empty;
        StateChanged?.Invoke(this, EventArgs.Empty);
        TriggerAutoSave();
    }

    public void UpdateBeyoundLarpNoticeDismissed(bool dismissed, bool persist = true)
    {
        BeyoundLarpNoticeDismissed = dismissed;
        StateChanged?.Invoke(this, EventArgs.Empty);
        if (persist)
        {
            TriggerAutoSave();
        }
    }

    public void UpdateActiveRuntimeTag(string? tag)
    {
        ActiveRuntimeTag = tag;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateSidebarCollapsed(bool collapsed, bool persist = true)
    {
        SidebarCollapsed = collapsed;
        StateChanged?.Invoke(this, EventArgs.Empty);
        if (persist)
        {
            TriggerAutoSave();
        }
    }

    /// <summary>Records that the first-run wizard was finished or dismissed so it does not reopen on its own.</summary>
    public void MarkFirstRunWizardCompleted()
    {
        if (FirstRunWizardCompleted)
        {
            return;
        }

        FirstRunWizardCompleted = true;
        TriggerAutoSave();
    }

    /// <summary>Saves the user's answer about anonymous error reports; it takes effect at once.</summary>
    public void UpdateErrorReportsEnabled(bool enabled)
    {
        ErrorReportsEnabled = enabled;
        StateChanged?.Invoke(this, EventArgs.Empty);
        TriggerAutoSave();
    }

    public void NotifyInstallationsChanged() => InstallationsChanged?.Invoke(this, EventArgs.Empty);

    public void UpdateLastCrashAdvice(CrashAdvice? advice)
    {
        LastCrashAdvice = advice;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task ApplyInstallationAsync(
        LocalLarpInstallation? installation,
        CancellationToken cancellationToken = default)
    {
        // Keep the profile being edited with its runtime, then switch to the new runtime's own profile.
        string previousRuntime = ActiveRuntimeId;
        _loadedSettings = _loadedSettings.WithProfile(previousRuntime, Profile);
        ActiveInstallation = installation;
        ActiveRuntimeTag = installation?.Id;
        if (!string.Equals(previousRuntime, ActiveRuntimeId, StringComparison.OrdinalIgnoreCase))
        {
            Profile = _loadedSettings.ResolveProfile(ActiveRuntimeId);
        }

        if (installation is not null)
        {
            // The installation's own configuration (options.ini, ...) exists before it is read or written: a new
            // version starts from its runtime's latest one. Without it LL simply starts from an empty file.
            if (_configStore is not null)
            {
                _ = await _configStore.EnsureAsync(installation, cancellationToken).ConfigureAwait(false);
            }

            _suppressAutoSave = true;
            try
            {
                if (string.IsNullOrWhiteSpace(GameExecutablePath) &&
                    !string.IsNullOrWhiteSpace(installation.DetectedGameDirectory))
                {
                    GameExecutablePath = installation.DetectedGameDirectory;
                }

                LaunchProfile hydrated = Profile;
                if (installation.DetectedConsoleProfile is { } detectedConsole)
                {
                    hydrated = hydrated with { Console = detectedConsole };
                }

                if (File.Exists(installation.OptionsIniPath))
                {
                    Result<IniDocument> iniRes = await _configSerializer
                        .LoadAsync(installation.OptionsIniPath, cancellationToken)
                        .ConfigureAwait(false);
                    if (iniRes.IsSuccess)
                    {
                        hydrated = LarpConfigMapper.ApplyIniOverrides(hydrated, iniRes.Value);
                    }
                }

                Profile = hydrated;
            }
            finally
            {
                _suppressAutoSave = false;
            }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task LoadLibraryAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_paths.LibraryFilePath))
        {
            GameLibrary = [];
            return;
        }

        try
        {
            string json = await File.ReadAllTextAsync(_paths.LibraryFilePath, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            GameLibrary = JsonSerializer.Deserialize<List<GameLibraryEntry>>(json) ?? [];
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            GameLibrary = [];
        }
    }

    public async Task AddOrUpdateLibraryEntryAsync(GameLibraryEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        List<GameLibraryEntry> updated = [.. GameLibrary];
        int existingIndex = updated.FindIndex(e => string.Equals(e.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
        if (existingIndex >= 0)
        {
            updated[existingIndex] = entry;
        }
        else
        {
            updated.Insert(0, entry);
        }

        GameLibrary = updated;
        Directory.CreateDirectory(_paths.WorkspaceDirectory);
        string json = JsonSerializer.Serialize(updated, new JsonSerializerOptions { WriteIndented = true });
        string tempPath = $"{_paths.LibraryFilePath}.{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(tempPath, json, Utf8NoBom, cancellationToken).ConfigureAwait(false);
        File.Move(tempPath, _paths.LibraryFilePath, overwrite: true);

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<Result> SaveOptionsIniAsync(CancellationToken cancellationToken = default)
    {
        string optionsPath = ActiveInstallation?.OptionsIniPath ?? Path.Combine(_paths.DataDirectory, "options.ini");
        bool exists = File.Exists(optionsPath);
        IniDocument doc = IniDocument.Empty();
        if (exists)
        {
            // A file LL cannot read is left as it is, never replaced by one holding only LL's keys.
            Result<IniDocument> loaded = await _configSerializer.LoadAsync(optionsPath, cancellationToken).ConfigureAwait(false);
            if (loaded.IsFailure)
            {
                return Result.Failure("options.unreadable", $"{optionsPath}: {loaded.Error!.Message}");
            }

            doc = loaded.Value;
        }

        Result<LarpInvocationPlan> planResult = await BuildInvocationPlanAsync(
            string.IsNullOrWhiteSpace(GameExecutablePath) ? "game.exe" : GameExecutablePath,
            cancellationToken).ConfigureAwait(false);
        if (planResult.IsFailure)
        {
            return Result.Failure(planResult.Error!);
        }

        RuntimeAdapterFamily family = ResolveActiveRuntime()?.Manifest.AdapterFamily ?? RuntimeAdapterFamily.LarpAmd;
        IReadOnlyList<string> set = OptionsIniUpdate.Apply(doc, exists, family, planResult.Value.OptionsIniValues);
        return set.Count == 0
            ? Result.Success()
            : await _configSerializer.SaveAsync(optionsPath, doc, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Loads the runtime catalog once so launch plans can be built synchronously (CLI preview).</summary>
    public async Task EnsureRuntimeCatalogAsync(CancellationToken cancellationToken = default)
    {
        if (_runtimeCatalog is not null && _catalogSnapshot is null)
        {
            RuntimeCatalogLoadReport report = await _runtimeCatalog.GetCatalogAsync(cancellationToken).ConfigureAwait(false);
            _catalogSnapshot = report.Catalog;
            RuntimeCatalogIssues = report.Issues;
        }
    }

    /// <summary>
    /// The catalog runtime of the active installation (<c>larp-amd</c> when nothing is active) and its adapter;
    /// null until the catalog is loaded or when there is none, in which case callers keep the <c>larp-amd</c> behaviour.
    /// </summary>
    public ActiveRuntime? ResolveActiveRuntime()
    {
        RuntimeManifest? manifest = _catalogSnapshot?.Find(ActiveInstallation?.RuntimeId ?? RuntimeIds.LarpAmd) ?? _catalogSnapshot?.DefaultRuntime;
        return manifest is null ? null : new ActiveRuntime(manifest, _runtimeAdapters.Resolve(manifest));
    }

    /// <summary>The <c>larp.exe</c> invocation for the active installation's runtime, built by its adapter.</summary>
    public Result<LarpInvocationPlan> BuildInvocationPlan(string gameExecutablePath)
    {
        ActiveRuntime? runtime = ResolveActiveRuntime();
        return runtime is null
            ? LarpConfigMapper.BuildInvocationPlan(Profile, gameExecutablePath)
            : runtime.Adapter.BuildInvocationPlan(runtime.Manifest, Profile, gameExecutablePath, CreateLaunchContext());
    }

    /// <inheritdoc cref="BuildInvocationPlan"/>
    public async Task<Result<LarpInvocationPlan>> BuildInvocationPlanAsync(string gameExecutablePath, CancellationToken cancellationToken = default)
    {
        await EnsureRuntimeCatalogAsync(cancellationToken).ConfigureAwait(false);
        return BuildInvocationPlan(gameExecutablePath);
    }

    /// <summary>Crash advice from the active runtime's own troubleshooting guide; null without a catalog.</summary>
    public async Task<CrashAdvice?> AnalyzeCrashAsync(int exitCode, string? logExcerpt = null, CancellationToken cancellationToken = default)
    {
        await EnsureRuntimeCatalogAsync(cancellationToken).ConfigureAwait(false);
        ActiveRuntime? runtime = ResolveActiveRuntime();
        return runtime?.Adapter.AnalyzeCrash(runtime.Manifest, exitCode, logExcerpt);
    }

    private RuntimeLaunchContext CreateLaunchContext() =>
        new(LocaleCode, Hardware?.Os ?? HostOs.Unknown, Hardware?.GpuVendor ?? GpuVendor.Unknown);

    private void TriggerAutoSave()
    {
        if (_suppressAutoSave)
        {
            return;
        }

        _ = SaveUserSettingsSafeAsync();
    }

    private async Task SaveUserSettingsSafeAsync()
    {
        try
        {
            await SaveUserSettingsAsync().ConfigureAwait(false);
        }
        catch
        {
            // Persistence failures must not crash the UI loop.
        }
    }

    public void Dispose() => _saveLock.Dispose();
}

/// <summary>A catalog runtime together with the adapter that knows how to launch it.</summary>
public sealed record ActiveRuntime(RuntimeManifest Manifest, IRuntimeAdapter Adapter);
