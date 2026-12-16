using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LL.App.Services;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Localization;
using LL.Core.Runtimes;
using LL.Core.Updates;

namespace LL.App.ViewModels;

/// <summary>
/// Runtime releases of any catalog runtime (runtime → channel → release, FULL or UPDATE, rollback) and LL's own
/// self-update. Everything runtime-specific comes from the catalog manifest and its adapter.
/// </summary>
public sealed partial class UpdatesViewModel : ViewModelBase
{
    private readonly ILarpUpdateService _larpUpdater;
    private readonly ILarpRuntimeManager _runtimeManager;
    private readonly ISelfUpdateService _selfUpdater;
    private readonly ILocalizationService _localization;
    private readonly LauncherStateStore _state;
    private readonly IAppShutdown _shutdown;
    private readonly IRuntimeCatalogSyncService? _catalogSync;
    private readonly RuntimeAdapterRegistry _adapters = RuntimeAdapterRegistry.CreateDefault();

    // Releases fetched for _fetchedRuntimeId; the visible list is this filtered by channel and RC choice.
    private IReadOnlyList<LarpReleaseInfo> _fetchedReleases = [];
    private string? _fetchedRuntimeId;
    private bool _selfUpdateChecked;
    private bool _hasCheckedOnce;
    private bool _catalogSyncedOnce;
    private readonly HashSet<string> _notFoundRuntimeIds = new(StringComparer.OrdinalIgnoreCase);
    private Error? _selfUpdateCheckError;
    private IReadOnlyList<LocalLarpInstallation> _installations = [];
    private LocalLarpInstallation? _updateBase;
    private LocalLarpInstallation? _replaceBase;
    private LocalLarpInstallation? _pendingDeleteInstallation;
    private bool _isSyncing;

    public UpdatesViewModel(
        ILarpUpdateService larpUpdater,
        ILarpRuntimeManager runtimeManager,
        ISelfUpdateService selfUpdater,
        ILocalizationService localization,
        LauncherStateStore state,
        IAppShutdown shutdown,
        IRuntimeCatalogSyncService? catalogSync = null)
    {
        ArgumentNullException.ThrowIfNull(larpUpdater);
        ArgumentNullException.ThrowIfNull(runtimeManager);
        ArgumentNullException.ThrowIfNull(selfUpdater);
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(shutdown);

        _larpUpdater = larpUpdater;
        _runtimeManager = runtimeManager;
        _selfUpdater = selfUpdater;
        _localization = localization;
        _state = state;
        _shutdown = shutdown;
        _catalogSync = catalogSync;

        _statusKey = "updates.status_ready";
        _statusMessage = _localization.Translate(_statusKey);
        _selfUpdateMessage = SelfUpdateStatusText();

        _localization.CurrentLocaleChanged += (_, _) => RefreshLocalizedFields();
        _state.InstallationsChanged += (_, _) => _ = RefreshLocalStateSafeAsync();
    }

    public ObservableCollection<RuntimeChoice> RuntimeOptions { get; } = [];

    public ObservableCollection<ChannelChoice> ChannelOptions { get; } = [];

    public ObservableCollection<LarpReleaseInfo> AvailableReleases { get; } = [];

    public ObservableCollection<InstallationChoice> InstalledInstallations { get; } = [];

    public ObservableCollection<MarkdownBlock> ChangelogBlocks { get; } = [];

    [ObservableProperty]
    private RuntimeChoice? _selectedRuntime;

    [ObservableProperty]
    private ChannelChoice? _selectedChannel;

    /// <summary>List release candidates (pre-releases) too; remembered per runtime.</summary>
    [ObservableProperty]
    private bool _includePrereleases;

    [ObservableProperty]
    private string _channelHint = string.Empty;

    [ObservableProperty]
    private string _channelWarning = string.Empty;

    [ObservableProperty]
    private LarpReleaseInfo? _selectedRelease;

    [ObservableProperty]
    private InstallationChoice? _selectedInstalled;

    [ObservableProperty]
    private string _changelogMarkdown = string.Empty;

    [ObservableProperty]
    private ShaderCacheImpact _cacheImpact = ShaderCacheImpact.Unknown;

    [ObservableProperty]
    private string _cacheImpactTitle = string.Empty;

    /// <summary>The release notes' own sentence about the shader cache (not translated: it is the publisher's text).</summary>
    [ObservableProperty]
    private string _cacheImpactSummary = string.Empty;

    [ObservableProperty]
    private bool _suggestsWaveLanesReset;

    [ObservableProperty]
    private string _packageText = string.Empty;

    [ObservableProperty]
    private string _checksumText = string.Empty;

    [ObservableProperty]
    private bool _isChecksumMissing;

    /// <summary>The release offers an UPDATE package and an LL-managed installation of the same channel can be its base.</summary>
    [ObservableProperty]
    private bool _canUseUpdatePackage;

    /// <summary>Install the small UPDATE package over the matching managed installation instead of the FULL one.</summary>
    [ObservableProperty]
    private bool _useUpdatePackage;

    [ObservableProperty]
    private string _fullModeText = string.Empty;

    [ObservableProperty]
    private string _updateModeText = string.Empty;

    [ObservableProperty]
    private string _updateUnavailableText = string.Empty;

    [ObservableProperty]
    private bool _overwritePreviousVersion;

    [ObservableProperty]
    private bool _canOverwritePreviousVersion;

    [ObservableProperty]
    private string _overwritePreviousVersionText = string.Empty;

    [ObservableProperty]
    private bool _isDeleteDialogOpen;

    [ObservableProperty]
    private bool _deleteIncludesData;

    [ObservableProperty]
    private string _deleteDialogMessage = string.Empty;

    [ObservableProperty]
    private string _deleteDataLabel = string.Empty;

    [ObservableProperty]
    private double _downloadProgress;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusMessage;

    // Key and arguments of the current status, so a language switch re-translates it; null for raw error text.
    private string? _statusKey;
    private IReadOnlyDictionary<string, string>? _statusArgs;

    [ObservableProperty]
    private LarpReleaseInfo? _availableSelfUpdate;

    [ObservableProperty]
    private string _selfUpdateMessage;

    /// <summary>Directory of the downloaded, verified LL build waiting to be installed; null until staged.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSelfUpdateStaged))]
    private string? _stagedSelfUpdatePath;

    public bool IsSelfUpdateStaged => StagedSelfUpdatePath is not null;

    [ObservableProperty]
    private bool _isSelfUpdateDownloading;

    [ObservableProperty]
    private double _selfUpdateProgress;

    public static Version CurrentAppVersion =>
        Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 1, 0);

    public bool IsCacheImpactNone => CacheImpact == ShaderCacheImpact.None;

    public bool IsCacheImpactPartial => CacheImpact == ShaderCacheImpact.Partial;

    public bool IsCacheImpactFull => CacheImpact == ShaderCacheImpact.Full;

    public bool IsCacheImpactUnknown => CacheImpact == ShaderCacheImpact.Unknown;

    public bool HasCacheImpactSummary => !string.IsNullOrWhiteSpace(CacheImpactSummary);

    /// <summary>True when the first start after installing rebuilds some or all shaders.</summary>
    public bool RequiresShaderRecompile => CacheImpact is ShaderCacheImpact.Partial or ShaderCacheImpact.Full;

    public bool HasChannelChoice => ChannelOptions.Count > 2; // "automatic" plus more than one channel

    public bool HasChannelWarning => !string.IsNullOrEmpty(ChannelWarning);

    public bool HasUpdateUnavailableText => !string.IsNullOrEmpty(UpdateUnavailableText);

    public bool HasSelectedRelease => SelectedRelease is not null;

    /// <summary>The channel releases are filtered by: the chosen one, else the one recommended for this hardware.</summary>
    public RuntimeChannelSpec? EffectiveChannel =>
        SelectedRuntime?.Manifest is not { } runtime
            ? null
            : SelectedChannel?.Channel
              ?? RuntimeCatalog.RecommendChannel(runtime, _state.Hardware)
              ?? runtime.Channels.FirstOrDefault();

    partial void OnCacheImpactChanged(ShaderCacheImpact value)
    {
        OnPropertyChanged(nameof(IsCacheImpactNone));
        OnPropertyChanged(nameof(IsCacheImpactPartial));
        OnPropertyChanged(nameof(IsCacheImpactFull));
        OnPropertyChanged(nameof(IsCacheImpactUnknown));
        OnPropertyChanged(nameof(RequiresShaderRecompile));
    }

    partial void OnCacheImpactSummaryChanged(string value) => OnPropertyChanged(nameof(HasCacheImpactSummary));

    partial void OnChannelWarningChanged(string value) => OnPropertyChanged(nameof(HasChannelWarning));

    partial void OnUpdateUnavailableTextChanged(string value) => OnPropertyChanged(nameof(HasUpdateUnavailableText));

    partial void OnSelectedRuntimeChanged(RuntimeChoice? value)
    {
        OnPropertyChanged(nameof(ExperimentalWarning));
        OnPropertyChanged(nameof(HasExperimentalWarning));
        OnPropertyChanged(nameof(DownWarning));
        OnPropertyChanged(nameof(IsSelectedRuntimeDown));
        if (_isSyncing || value is null)
        {
            return;
        }

        _isSyncing = true;
        try
        {
            IncludePrereleases = _state.IncludePrereleasesFor(value.Manifest.Id);
            RebuildChannelOptions(value.Manifest, _state.PreferredChannelFor(value.Manifest.Id));
        }
        finally
        {
            _isSyncing = false;
        }

        SavePreferences();
        bool needsFetch = !string.Equals(_fetchedRuntimeId, value.Manifest.Id, StringComparison.OrdinalIgnoreCase);
        if (needsFetch)
        {
            _fetchedReleases = [];
            _fetchedRuntimeId = null;
        }

        ApplyReleaseFilter();

        // Releases are fetched per runtime: picking another one loads its list (the client caches recent answers).
        if (needsFetch && _hasCheckedOnce && !IsBusy)
        {
            _ = CheckForUpdatesSafeAsync();
        }
    }

    /// <summary>Warning shown while an experimental runtime (LarpCity Neo) is selected; empty otherwise.</summary>
    public string ExperimentalWarning =>
        SelectedRuntime?.Manifest is { IsExperimental: true } runtime
            ? _localization.Translate("updates.experimental_warning", new Dictionary<string, string> { ["runtime"] = runtime.DisplayName })
            : string.Empty;

    public bool HasExperimentalWarning => SelectedRuntime?.Manifest.IsExperimental == true;

    public bool IsSelectedRuntimeDown => SelectedRuntime?.IsDown == true;

    public string DownWarning =>
        SelectedRuntime is { IsDown: true } choice
            ? _localization.Translate("updates.down_warning", new Dictionary<string, string> { ["runtime"] = choice.Manifest.DisplayName })
            : string.Empty;

    /// <summary>True once a release fetch for the selected runtime succeeded (the Updates tab then skips its automatic check).</summary>
    public bool HasFetchedReleases =>
        _fetchedRuntimeId is not null &&
        string.Equals(_fetchedRuntimeId, SelectedRuntime?.Manifest.Id, StringComparison.OrdinalIgnoreCase);

    private async Task CheckForUpdatesSafeAsync()
    {
        try
        {
            await CheckForUpdatesAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SetRawStatus(ex.Message, isListStatus: true);
        }
    }

    partial void OnSelectedChannelChanged(ChannelChoice? value)
    {
        if (_isSyncing)
        {
            return;
        }

        SavePreferences();
        ApplyReleaseFilter();
    }

    partial void OnIncludePrereleasesChanged(bool value)
    {
        if (_isSyncing)
        {
            return;
        }

        SavePreferences();
        ApplyReleaseFilter();
    }

    partial void OnSelectedReleaseChanged(LarpReleaseInfo? value)
    {
        OnPropertyChanged(nameof(HasSelectedRelease));
        ChangelogBlocks.Clear();
        _isSyncing = true;
        try
        {
            UseUpdatePackage = false;
        }
        finally
        {
            _isSyncing = false;
        }

        RefreshReleaseDetails();
        SyncSelectedReleaseItem();

        if (value is null)
        {
            ChangelogMarkdown = string.Empty;
            return;
        }

        ChangelogMarkdown = value.BodyMarkdown;
        foreach (MarkdownBlock block in MarkdownDocumentParser.Parse(value.BodyMarkdown))
        {
            ChangelogBlocks.Add(block);
        }
    }

    partial void OnUseUpdatePackageChanged(bool value)
    {
        if (!_isSyncing)
        {
            RefreshReleaseDetails();
        }

        NotifySelectionState();
    }

    /// <summary>Loads the catalog into the runtime/channel pickers and lists every installation with its badges.</summary>
    [RelayCommand]
    public async Task RefreshLocalStateAsync(CancellationToken cancellationToken = default)
    {
        await _state.EnsureRuntimeCatalogAsync(cancellationToken).ConfigureAwait(true);
        RebuildRuntimeOptions();

        Result<IReadOnlyList<LocalLarpInstallation>>? installed = await _runtimeManager.GetInstallationsAsync(cancellationToken).ConfigureAwait(true);
        _installations = installed is { IsSuccess: true } ? installed.Value : [];

        Result<LocalLarpInstallation?>? activeInst = await _runtimeManager.GetActiveInstallationAsync(cancellationToken).ConfigureAwait(true);
        LocalLarpInstallation? active = activeInst is { IsSuccess: true } ? activeInst.Value : null;

        Result<string?>? activeTag = await _runtimeManager.GetActiveTagAsync(cancellationToken).ConfigureAwait(true);
        if (activeTag is { IsSuccess: true })
        {
            _state.UpdateActiveRuntimeTag(activeTag.Value);
        }

        IReadOnlyDictionary<string, InstallationDiskUsage> sizes = await RuntimeText.MeasureAsync(_runtimeManager, _installations, cancellationToken).ConfigureAwait(true);
        InstalledInstallations.Clear();
        foreach (LocalLarpInstallation installation in _installations)
        {
            InstalledInstallations.Add(RuntimeText.Describe(
                _localization, _state.RuntimeCatalog, installation, sizes.TryGetValue(installation.Id, out InstallationDiskUsage? size) ? size : null));
        }

        string? activeId = active?.Id ?? (activeTag is { IsSuccess: true } ? activeTag.Value : null);
        _activeInstallationId = activeId;
        SelectedInstalled = InstalledInstallations.FirstOrDefault(i => string.Equals(i.Installation.Id, activeId, StringComparison.OrdinalIgnoreCase));
        RebuildInstalledRows();

        if (active is not null || _state.ActiveInstallation is not null)
        {
            await _state.ApplyInstallationAsync(active, cancellationToken).ConfigureAwait(true);
        }

        RefreshReleaseDetails();
        RebuildReleaseItems();
    }

    /// <summary>Another screen added, removed or activated an installation: keep the installed list in step.</summary>
    private async Task RefreshLocalStateSafeAsync()
    {
        try
        {
            await RefreshLocalStateAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SetRawStatus(ex.Message);
        }
    }

    [RelayCommand]
    public async Task CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        _hasCheckedOnce = true;
        try
        {
            if (_catalogSync is not null && !_catalogSyncedOnce)
            {
                _catalogSyncedOnce = true;
                Result<RuntimeCatalogSyncOutcome> syncResult = await _catalogSync.SyncAsync(cancellationToken).ConfigureAwait(true);
                if (syncResult.IsSuccess && syncResult.Value.UpdatedFiles > 0)
                {
                    await _state.ReloadRuntimeCatalogAsync(cancellationToken).ConfigureAwait(true);
                }
            }

            await _state.EnsureRuntimeCatalogAsync(cancellationToken).ConfigureAwait(true);
            RebuildRuntimeOptions();

            if (SelectedRuntime?.Manifest is not { } runtime)
            {
                SetStatus("updates.status_no_runtimes");
            }
            else if (runtime.IsDown)
            {
                _fetchedReleases = [];
                _fetchedRuntimeId = runtime.Id;
                ApplyReleaseFilter();
                SetStatus("updates.error_not_found", new Dictionary<string, string> { ["runtime"] = runtime.DisplayName });
            }
            else
            {
                SetStatus("updates.status_fetching");
                IsFetching = true;
                Result<IReadOnlyList<LarpReleaseInfo>>? larpRes;
                try
                {
                    larpRes = await _larpUpdater.FetchReleasesAsync(runtime, cancellationToken).ConfigureAwait(true);
                }
                finally
                {
                    IsFetching = false;
                }

                if (larpRes is { IsSuccess: true })
                {
                    if (_notFoundRuntimeIds.Remove(runtime.Id))
                    {
                        RebuildRuntimeOptions(force: true);
                        OnPropertyChanged(nameof(IsSelectedRuntimeDown));
                        OnPropertyChanged(nameof(DownWarning));
                    }

                    _fetchedReleases = larpRes.Value;
                    _fetchedRuntimeId = runtime.Id;
                    SetStatus("updates.status_ready");
                    ApplyReleaseFilter();
                }
                else if (larpRes?.Error?.Code == "github.not_found")
                {
                    if (_notFoundRuntimeIds.Add(runtime.Id))
                    {
                        RebuildRuntimeOptions(force: true);
                    }

                    OnPropertyChanged(nameof(IsSelectedRuntimeDown));
                    OnPropertyChanged(nameof(DownWarning));
                    _fetchedReleases = [];
                    _fetchedRuntimeId = runtime.Id;
                    ApplyReleaseFilter();
                    SetStatus("updates.error_not_found", new Dictionary<string, string> { ["runtime"] = runtime.DisplayName });
                }
                else if (larpRes?.Error?.Code == "github.rate_limited")
                {
                    SetStatus("updates.error_rate_limited");
                }
                else
                {
                    SetRawStatus(larpRes?.Error?.Message ?? string.Empty, isListStatus: true);
                }
            }

            Result<LarpReleaseInfo?>? selfRes = await _selfUpdater.CheckForUpdateAsync(CurrentAppVersion, cancellationToken).ConfigureAwait(true);
            if (selfRes is not null)
            {
                _selfUpdateChecked = true;
                _selfUpdateCheckError = selfRes.IsFailure ? selfRes.Error : null;
                if (selfRes.IsSuccess)
                {
                    AvailableSelfUpdate = selfRes.Value;
                }

                if (!IsSelfUpdateStaged)
                {
                    SelfUpdateMessage = SelfUpdateStatusText();
                }
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Installs the selected release for the effective channel: FULL, or UPDATE over the matching managed install.</summary>
    [RelayCommand]
    public async Task InstallSelectedReleaseAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy || SelectedRelease is null || SelectedRuntime?.Manifest is not { } runtime || EffectiveChannel is not { } channel)
        {
            return;
        }

        LarpReleaseInfo release = SelectedRelease;
        LocalLarpInstallation? updateBase = UseUpdatePackage && CanUseUpdatePackage ? _updateBase : null;
        LocalLarpInstallation? replaceTarget = OverwritePreviousVersion ? (updateBase ?? _replaceBase) : null;
        string? requestBaseId = updateBase?.Id ?? replaceTarget?.Id;
        bool replaceBase = replaceTarget is not null && replaceTarget.IsManaged;
        // A package that finishes itself (VODKA's get-runtimes.ps1) can download for minutes: show what it is doing.
        Progress<string> setupOutput = new(line =>
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                SetStatus("updates.status_setup", new Dictionary<string, string> { ["line"] = line.Trim() });
            }
        });
        RuntimeInstallRequest request = new(
            runtime,
            channel,
            release,
            updateBase is null ? RuntimeInstallMode.Full : RuntimeInstallMode.IncrementalUpdate,
            requestBaseId,
            SetupOutput: setupOutput,
            ReplaceBaseInstallation: replaceBase);

        IsBusy = true;
        IsInstalling = true;
        DownloadProgress = 0;
        SetStatus("updates.status_installing");
        try
        {
            Progress<double> progress = new(p => DownloadProgress = p * 100.0);
            Result<RuntimeInstallOutcome>? result = await _larpUpdater.InstallReleaseAsync(request, progress, cancellationToken).ConfigureAwait(true);

            if (result is { IsSuccess: true })
            {
                await RefreshLocalStateAsync(cancellationToken).ConfigureAwait(true);
                _state.NotifyInstallationsChanged();
                SetStatus("updates.status_installed", new Dictionary<string, string> { ["tag"] = release.TagName });
            }
            else
            {
                ShowInstallError(result?.Error, runtime, channel);
            }
        }
        finally
        {
            IsInstalling = false;
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task ActivateSelectedInstalledAsync(CancellationToken cancellationToken = default)
    {
        if (SelectedInstalled?.Installation is not { } installation)
        {
            return;
        }

        Result result = await _runtimeManager.ActivateTagAsync(installation.Id, cancellationToken).ConfigureAwait(true);
        if (result.IsSuccess)
        {
            _state.UpdateActiveRuntimeTag(installation.Id);
            await _state.ApplyInstallationAsync(installation, cancellationToken).ConfigureAwait(true);
            _state.NotifyInstallationsChanged();
            SetStatus("updates.status_rollback_ok", new Dictionary<string, string> { ["tag"] = installation.DisplayName });
            _activeInstallationId = installation.Id;
            RebuildInstalledRows();
            RefreshReleaseDetails();
            RebuildReleaseItems();
        }
        else
        {
            SetRawStatus(result.Error?.Message ?? string.Empty);
        }
    }

    [RelayCommand]
    public void RequestDeleteInstallation(InstalledRow? row)
    {
        if (row?.Choice.Installation is not { } target || IsBusy)
        {
            return;
        }

        _pendingDeleteInstallation = target;
        DeleteIncludesData = false;
        DeleteDialogMessage = _localization.Translate(
            target.IsManaged ? "runtime.delete_message_managed" : "runtime.delete_message_local",
            new Dictionary<string, string> { ["name"] = target.DisplayName, ["path"] = target.RootPath });
        DeleteDataLabel = _localization.Translate(
            target.IsManaged ? "runtime.delete_data_managed" : "runtime.delete_data_local",
            new Dictionary<string, string> { ["path"] = target.IsManaged ? target.DataDirectoryPath : Path.Combine(target.RootPath, "data") });
        IsDeleteDialogOpen = true;
    }

    [RelayCommand]
    public void CancelDeleteInstallation()
    {
        IsDeleteDialogOpen = false;
        _pendingDeleteInstallation = null;
    }

    [RelayCommand]
    public async Task ConfirmDeleteInstallationAsync(CancellationToken cancellationToken = default)
    {
        if (_pendingDeleteInstallation is not { } target)
        {
            return;
        }

        bool deleteData = DeleteIncludesData;
        IsDeleteDialogOpen = false;
        _pendingDeleteInstallation = null;

        Result deleted = await _runtimeManager
            .DeleteInstallationAsync(target.Id, deleteData, cancellationToken)
            .ConfigureAwait(true);

        if (deleted is { IsFailure: true })
        {
            SetRawStatus(deleted.Error?.Message ?? string.Empty);
            return;
        }

        await RefreshLocalStateAsync(cancellationToken).ConfigureAwait(true);
        _state.NotifyInstallationsChanged();
        SetStatus(
            deleteData ? "runtime.deleted_with_data" : "runtime.deleted_ok",
            new Dictionary<string, string> { ["name"] = target.DisplayName });
    }

    [RelayCommand]
    public async Task StageSelfUpdateAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy || AvailableSelfUpdate is null)
        {
            return;
        }

        LarpReleaseInfo release = AvailableSelfUpdate;
        IsBusy = true;
        IsSelfUpdateDownloading = true;
        SelfUpdateProgress = 0;
        StagedSelfUpdatePath = null;
        SelfUpdateMessage = _localization.Translate(
            "updates.self_downloading",
            new Dictionary<string, string> { ["tag"] = release.TagName });
        try
        {
            Progress<double> progress = new(p => SelfUpdateProgress = p * 100.0);
            Result<string> result = await _selfUpdater.StageUpdateAsync(release, progress, cancellationToken).ConfigureAwait(true);
            if (result.IsSuccess)
            {
                StagedSelfUpdatePath = result.Value;
                SelfUpdateMessage = _localization.Translate(
                    "updates.self_staged",
                    new Dictionary<string, string> { ["tag"] = release.TagName });
            }
            else
            {
                SelfUpdateMessage = InstallFailedMessage(result.Error);
            }
        }
        finally
        {
            IsSelfUpdateDownloading = false;
            IsBusy = false;
        }
    }

    /// <summary>Hands the staged build to the update helper and closes LL so its files can be replaced.</summary>
    [RelayCommand]
    public void InstallStagedSelfUpdate()
    {
        if (IsBusy || StagedSelfUpdatePath is null)
        {
            return;
        }

        Result result = _selfUpdater.LaunchInstaller(StagedSelfUpdatePath);
        if (result.IsFailure)
        {
            SelfUpdateMessage = InstallFailedMessage(result.Error);
            return;
        }

        SelfUpdateMessage = _localization.Translate(
            "updates.self_installing",
            new Dictionary<string, string> { ["tag"] = AvailableSelfUpdate?.TagName ?? string.Empty });
        _shutdown.RequestShutdown();
    }

    private void RebuildRuntimeOptions(bool force = false)
    {
        IReadOnlyList<RuntimeManifest> runtimes = _state.RuntimeCatalog?.Runtimes ?? [];
        string? keepId = SelectedRuntime?.Manifest.Id ?? _state.PreferredRuntimeId;

        if (force || !RuntimeOptions.Select(static o => o.Manifest).SequenceEqual(runtimes))
        {
            _isSyncing = true;
            try
            {
                SelectedRuntime = null;
                RuntimeOptions.Clear();
                foreach (RuntimeManifest runtime in runtimes)
                {
                    RuntimeOptions.Add(new RuntimeChoice(runtime, runtime.DisplayName, _notFoundRuntimeIds.Contains(runtime.Id)));
                }
            }
            finally
            {
                _isSyncing = false;
            }
        }

        if (SelectedRuntime is null && RuntimeOptions.Count > 0)
        {
            SelectedRuntime = RuntimeOptions.FirstOrDefault(o => string.Equals(o.Manifest.Id, keepId, StringComparison.OrdinalIgnoreCase))
                ?? RuntimeOptions[0];
        }
    }

    private void RebuildChannelOptions(RuntimeManifest runtime, string? preferredChannelId)
    {
        RuntimeChannelSpec? recommended = RuntimeCatalog.RecommendChannel(runtime, _state.Hardware);
        ChannelOptions.Clear();
        ChannelOptions.Add(new ChannelChoice(
            null,
            recommended is null
                ? _localization.Translate("updates.channel_auto")
                : _localization.Translate("updates.channel_auto_named", new Dictionary<string, string> { ["channel"] = RuntimeText.Channel(_localization, recommended) })));
        foreach (RuntimeChannelSpec channel in runtime.Channels)
        {
            ChannelOptions.Add(new ChannelChoice(channel, RuntimeText.Channel(_localization, channel)));
        }

        SelectedChannel = ChannelOptions.FirstOrDefault(o => o.Channel is not null && string.Equals(o.Channel.Id, preferredChannelId, StringComparison.OrdinalIgnoreCase))
            ?? ChannelOptions[0];
        OnPropertyChanged(nameof(HasChannelChoice));
    }

    private void SavePreferences()
    {
        if (SelectedRuntime?.Manifest is { } runtime)
        {
            _state.UpdateRuntimePreferences(runtime.Id, SelectedChannel?.Channel?.Id, IncludePrereleases);
        }
    }

    /// <summary>Shows the fetched releases that belong to the effective channel, newest first.</summary>
    private void ApplyReleaseFilter()
    {
        string? keepTag = SelectedRelease?.TagName;
        AvailableReleases.Clear();

        RuntimeChannelSpec? channel = EffectiveChannel;
        RefreshChannelTexts(channel);
        if (SelectedRuntime?.Manifest is { } runtime && channel is not null && string.Equals(_fetchedRuntimeId, runtime.Id, StringComparison.OrdinalIgnoreCase))
        {
            IReadOnlyList<LarpReleaseInfo> inChannel = RuntimeReleaseFilter.ForChannel(runtime, channel, _fetchedReleases, IncludePrereleases);
            foreach (LarpReleaseInfo release in inChannel)
            {
                AvailableReleases.Add(release);
            }

            RefreshReleaseCountStatus(runtime, channel);
        }

        LarpReleaseInfo? next = AvailableReleases.FirstOrDefault(r => r.TagName == keepTag) ?? AvailableReleases.FirstOrDefault();
        if (ReferenceEquals(next, SelectedRelease))
        {
            // Same release, other channel: its package, checksum and UPDATE base differ.
            RefreshReleaseDetails();
        }
        else
        {
            SelectedRelease = next;
        }

        RebuildReleaseItems();
    }

    /// <summary>After a fetch, says whether the channel has releases, or only RCs (e.g. LarpCity's Arc channel).</summary>
    private void RefreshReleaseCountStatus(RuntimeManifest runtime, RuntimeChannelSpec channel)
    {
        if (_statusKey is not ("updates.status_ready" or "updates.status_no_releases" or "updates.status_only_prereleases"))
        {
            return;
        }

        if (AvailableReleases.Count > 0)
        {
            SetStatus("updates.status_ready");
        }
        else if (!IncludePrereleases && RuntimeReleaseFilter.ForChannel(runtime, channel, _fetchedReleases, includePrereleases: true).Count > 0)
        {
            SetStatus("updates.status_only_prereleases");
        }
        else
        {
            SetStatus("updates.status_no_releases");
        }
    }

    private void RefreshChannelTexts(RuntimeChannelSpec? channel)
    {
        ChannelHint = channel is null
            ? string.Empty
            : _localization.Translate("updates.channel_hint", new Dictionary<string, string> { ["channel"] = RuntimeText.Channel(_localization, channel) });

        ChannelWarning = channel is not null && _state.Hardware is { } hardware && !RuntimeCatalog.IsCompatible(channel, hardware)
            ? _localization.Translate(
                "updates.channel_incompatible",
                new Dictionary<string, string>
                {
                    ["channel"] = RuntimeText.Channel(_localization, channel),
                    ["gpu"] = hardware.GpuName
                })
            : string.Empty;
    }

    /// <summary>Package, checksum source, FULL/UPDATE choice and the tri-state shader cache notice of the selected release.</summary>
    private void RefreshReleaseDetails()
    {
        LarpReleaseInfo? release = SelectedRelease;
        RuntimeManifest? runtime = SelectedRuntime?.Manifest;
        RuntimeChannelSpec? channel = EffectiveChannel;
        _updateBase = null;
        _replaceBase = null;
        CanUseUpdatePackage = false;
        CanOverwritePreviousVersion = false;
        OverwritePreviousVersionText = string.Empty;
        UpdateModeText = string.Empty;
        UpdateUnavailableText = string.Empty;

        if (release is null || runtime is null || channel is null)
        {
            CacheImpact = ShaderCacheImpact.Unknown;
            CacheImpactTitle = string.Empty;
            CacheImpactSummary = string.Empty;
            SuggestsWaveLanesReset = false;
            PackageText = string.Empty;
            ChecksumText = string.Empty;
            IsChecksumMissing = false;
            FullModeText = string.Empty;
            HasPackage = false;
            return;
        }

        IRuntimeAdapter adapter = _adapters.Resolve(runtime);
        ChangelogAnalysis analysis = adapter.AnalyzeChangelog(runtime, release.BodyMarkdown);
        CacheImpact = analysis.CacheImpact;
        CacheImpactSummary = analysis.CacheImpactSummary ?? string.Empty;
        SuggestsWaveLanesReset = analysis.SuggestsWaveLanesReset;
        CacheImpactTitle = _localization.Translate(analysis.CacheImpact switch
        {
            ShaderCacheImpact.None => "updates.cache_none_title",
            ShaderCacheImpact.Partial => "updates.cache_partial_title",
            ShaderCacheImpact.Full => "updates.cache_full_title",
            _ => "updates.cache_unknown_title"
        });

        Result<RuntimeAssetSelection> full = adapter.SelectAssets(runtime, channel, release, RuntimeInstallMode.Full);
        Result<RuntimeAssetSelection> update = adapter.SelectAssets(runtime, channel, release, RuntimeInstallMode.IncrementalUpdate);
        FullModeText = full.IsSuccess
            ? _localization.Translate("updates.mode_full", new Dictionary<string, string> { ["size"] = FormatSize(full.Value.Package.SizeBytes) })
            : string.Empty;

        if (update.IsSuccess)
        {
            _updateBase = FindUpdateBase(runtime, channel);
            if (_updateBase is not null)
            {
                CanUseUpdatePackage = true;
                UpdateModeText = _localization.Translate(
                    "updates.mode_update",
                    new Dictionary<string, string>
                    {
                        ["size"] = FormatSize(update.Value.Package.SizeBytes),
                        ["base"] = _updateBase.DisplayName
                    });
            }
            else
            {
                UpdateUnavailableText = _localization.Translate(
                    "updates.mode_update_no_base",
                    new Dictionary<string, string>
                    {
                        ["runtime"] = runtime.DisplayName,
                        ["channel"] = RuntimeText.Channel(_localization, channel)
                    });
            }
        }

        if (!CanUseUpdatePackage && UseUpdatePackage)
        {
            _isSyncing = true;
            try
            {
                UseUpdatePackage = false;
            }
            finally
            {
                _isSyncing = false;
            }
        }

        Result<RuntimeAssetSelection> chosen = UseUpdatePackage && update.IsSuccess ? update : full;
        if (chosen.IsFailure)
        {
            PackageText = _localization.Translate(
                "updates.package_missing",
                new Dictionary<string, string> { ["channel"] = RuntimeText.Channel(_localization, channel) });
            ChecksumText = string.Empty;
            IsChecksumMissing = false;
            HasPackage = false;
            return;
        }

        HasPackage = true;

        ReleaseAssetInfo package = chosen.Value.Package;
        PackageText = _localization.Translate(
            "updates.package_line",
            new Dictionary<string, string> { ["asset"] = package.Name, ["size"] = FormatSize(package.SizeBytes) });

        string targetId = ManagedInstallationIds.Create(runtime, channel, release.TagName);
        LocalLarpInstallation? candidateBase = UseUpdatePackage && CanUseUpdatePackage ? _updateBase : FindUpdateBase(runtime, channel);
        if (candidateBase is { IsManaged: true } && !string.Equals(candidateBase.Id, targetId, StringComparison.OrdinalIgnoreCase))
        {
            _replaceBase = candidateBase;
            CanOverwritePreviousVersion = true;
            OverwritePreviousVersionText = UseUpdatePackage && CanUseUpdatePackage
                ? _localization.Translate("updates.overwrite_incremental", new Dictionary<string, string> { ["base"] = candidateBase.DisplayName, ["tag"] = release.TagName })
                : _localization.Translate("updates.overwrite_full", new Dictionary<string, string> { ["base"] = candidateBase.DisplayName });
        }

        string checksumKey;
        Dictionary<string, string>? checksumArgs = null;
        if (package.Sha256Digest is not null)
        {
            checksumKey = "updates.checksum_github";
        }
        else if (chosen.Value.ChecksumAsset is { } checksumFile)
        {
            checksumKey = "updates.checksum_file";
            checksumArgs = new Dictionary<string, string> { ["file"] = checksumFile.Name };
        }
        else if (ReleaseChecksums.Parse(release.BodyMarkdown).ContainsKey(package.Name))
        {
            checksumKey = "updates.checksum_notes";
        }
        else
        {
            checksumKey = "updates.checksum_none";
        }

        ChecksumText = _localization.Translate(checksumKey, checksumArgs);
        IsChecksumMissing = checksumKey == "updates.checksum_none";
    }

    /// <summary>
    /// An LL-managed installation of the same runtime and channel to lay an UPDATE over (the active one first).
    /// Local folders are never offered: updating them means changing the user's own files in place.
    /// </summary>
    private LocalLarpInstallation? FindUpdateBase(RuntimeManifest runtime, RuntimeChannelSpec channel) =>
        _installations
            .Where(i => i.IsManaged &&
                        string.Equals(i.RuntimeId, runtime.Id, StringComparison.OrdinalIgnoreCase) &&
                        (string.Equals(i.ChannelId, channel.Id, StringComparison.OrdinalIgnoreCase) || (i.ChannelId is null && runtime.Channels.Count == 1)))
            .OrderByDescending(i => string.Equals(i.Id, _state.ActiveInstallation?.Id, StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();

    private void ShowInstallError(Error? error, RuntimeManifest runtime, RuntimeChannelSpec channel)
    {
        string? key = error?.Code switch
        {
            "runtime.checksum_missing" => "updates.error_checksum_missing",
            "runtime.checksum_conflict" => "updates.error_checksum_conflict",
            "update.checksum_mismatch" => "updates.error_checksum_mismatch",
            "runtime.asset_not_found" or "runtime.asset_ambiguous" => "updates.error_asset_not_found",
            "runtime.update_base_not_found" or "runtime.update_base_mismatch" or "runtime.update_base_required" => "updates.error_update_base",
            "runtime.package_invalid" => "updates.error_package_invalid",
            "runtime.setup_failed" or "runtime.setup_unsupported" => "updates.error_setup_failed",
            _ => null
        };

        if (key is null)
        {
            SetRawStatus(error?.Message ?? string.Empty);
            return;
        }

        SetStatus(key, new Dictionary<string, string>
        {
            ["channel"] = RuntimeText.Channel(_localization, channel),
            ["executable"] = string.Join(" / ", runtime.PackageLayout.ExecutableRelativePaths),
            ["script"] = runtime.PackageLayout.Setup?.ScriptRelativePath ?? string.Empty,
            ["reason"] = error?.Message ?? string.Empty
        });
    }

    private string FormatSize(long bytes) => bytes <= 0 ? "?" : RuntimeText.FormatSize(_localization, bytes);

    private string SelfUpdateStatusText()
    {
        Dictionary<string, string> version = new() { ["version"] = CurrentAppVersion.ToString(3) };
        if (AvailableSelfUpdate is not null)
        {
            return _localization.Translate(
                "updates.self_available",
                new Dictionary<string, string>
                {
                    ["tag"] = AvailableSelfUpdate.TagName,
                    ["title"] = AvailableSelfUpdate.Title
                });
        }

        // Never claim "up to date" without an answer from GitHub: a failed check says so.
        return _selfUpdateCheckError switch
        {
            { Code: "github.rate_limited" } => _localization.Translate("updates.self_check_rate_limited", version),
            { } error => _localization.Translate(
                "updates.self_check_failed",
                new Dictionary<string, string> { ["version"] = version["version"], ["error"] = error.Message }),
            null when !_selfUpdateChecked => _localization.Translate("updates.self_not_checked", version),
            null => _localization.Translate("updates.self_up_to_date", version)
        };
    }

    private string InstallFailedMessage(Error? error) =>
        error?.Code == "self_update.dev_build"
            ? _localization.Translate("updates.self_dev_build")
            : _localization.Translate(
                "updates.self_install_failed",
                new Dictionary<string, string> { ["error"] = error?.Message ?? string.Empty });

    private void SetStatus(string key, IReadOnlyDictionary<string, string>? args = null)
    {
        _statusKey = key;
        _statusArgs = args;
        StatusMessage = _localization.Translate(key, args);
        NotifyStatusState();
    }

    /// <param name="isListStatus">True for a failed release fetch (shown with the list), false for a failed action.</param>
    private void SetRawStatus(string message, bool isListStatus = false)
    {
        _statusKey = null;
        _statusArgs = null;
        _rawStatusIsList = isListStatus;
        StatusMessage = message;
        NotifyStatusState();
    }

    private void RefreshLocalizedFields()
    {
        OnPropertyChanged(nameof(ExperimentalWarning));
        OnPropertyChanged(nameof(DownWarning));
        if (_statusKey is not null)
        {
            StatusMessage = _localization.Translate(_statusKey, _statusArgs);
        }

        if (SelectedRuntime?.Manifest is { } runtime)
        {
            string? channelId = SelectedChannel?.Channel?.Id;
            _isSyncing = true;
            try
            {
                RebuildChannelOptions(runtime, channelId);
            }
            finally
            {
                _isSyncing = false;
            }
        }

        for (int i = 0; i < InstalledInstallations.Count; i++)
        {
            InstallationChoice item = InstalledInstallations[i];
            InstallationChoice relabelled = RuntimeText.Describe(_localization, _state.RuntimeCatalog, item.Installation, item.DiskUsage);
            bool wasSelected = ReferenceEquals(SelectedInstalled, item);
            InstalledInstallations[i] = relabelled;
            if (wasSelected)
            {
                SelectedInstalled = relabelled;
            }
        }

        RefreshChannelTexts(EffectiveChannel);
        RefreshReleaseDetails();
        RebuildInstalledRows();
        RebuildReleaseItems();
        OnPropertyChanged(nameof(SelfUpdateVersionText));
        if (!IsSelfUpdateStaged)
        {
            SelfUpdateMessage = SelfUpdateStatusText();
        }
    }
}
