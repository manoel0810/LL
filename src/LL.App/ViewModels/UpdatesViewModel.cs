using System.Collections.ObjectModel;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LL.App.Services;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Localization;
using LL.Core.Updates;

namespace LL.App.ViewModels;

/// <summary>
/// ViewModel managing both <c>iceboerg00/larp-amd</c> runtime releases (with rollback) and LL launcher self-updates.
/// </summary>
public sealed partial class UpdatesViewModel : ViewModelBase
{
    private readonly ILarpUpdateService _larpUpdater;
    private readonly ILarpRuntimeManager _runtimeManager;
    private readonly ISelfUpdateService _selfUpdater;
    private readonly ILocalizationService _localization;
    private readonly LauncherStateStore _state;
    private readonly IAppShutdown _shutdown;

    public UpdatesViewModel(
        ILarpUpdateService larpUpdater,
        ILarpRuntimeManager runtimeManager,
        ISelfUpdateService selfUpdater,
        ILocalizationService localization,
        LauncherStateStore state,
        IAppShutdown shutdown)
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

        _statusKey = "updates.status_ready";
        _statusMessage = _localization.Translate(_statusKey);
        _selfUpdateMessage = _localization.Translate(
            "updates.self_up_to_date",
            new Dictionary<string, string> { ["version"] = CurrentAppVersion.ToString(3) });

        _localization.CurrentLocaleChanged += (_, _) => RefreshLocalizedFields();
    }

    public ObservableCollection<LarpReleaseInfo> AvailableReleases { get; } = [];

    public ObservableCollection<string> InstalledTags { get; } = [];

    public ObservableCollection<MarkdownBlock> ChangelogBlocks { get; } = [];

    [ObservableProperty]
    private LarpReleaseInfo? _selectedRelease;

    [ObservableProperty]
    private string? _selectedInstalledTag;

    [ObservableProperty]
    private string _changelogMarkdown = string.Empty;

    [ObservableProperty]
    private bool _requiresShaderRecompile;

    [ObservableProperty]
    private bool _suggestsWaveLanesReset;

    [ObservableProperty]
    private string _shaderRecompileBannerText = string.Empty;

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

    partial void OnSelectedReleaseChanged(LarpReleaseInfo? value)
    {
        ChangelogBlocks.Clear();

        if (value is null)
        {
            ChangelogMarkdown = string.Empty;
            RequiresShaderRecompile = false;
            SuggestsWaveLanesReset = false;
            ShaderRecompileBannerText = string.Empty;
            return;
        }

        ChangelogMarkdown = value.BodyMarkdown;
        foreach (MarkdownBlock block in MarkdownDocumentParser.Parse(value.BodyMarkdown))
        {
            ChangelogBlocks.Add(block);
        }

        ChangelogAnalysis analysis = ChangelogParser.Analyze(value.BodyMarkdown);
        RequiresShaderRecompile = analysis.RequiresShaderRecompile;
        SuggestsWaveLanesReset = analysis.SuggestsWaveLanesReset;
        ShaderRecompileBannerText = analysis.RequiresShaderRecompile
            ? _localization.Translate(
                "updates.shader_recompile_warning",
                new Dictionary<string, string> { ["version"] = value.TagName })
            : string.Empty;
    }

    [RelayCommand]
    public async Task RefreshLocalStateAsync(CancellationToken cancellationToken = default)
    {
        Result<IReadOnlyList<string>>? installed = await _runtimeManager.GetInstalledTagsAsync(cancellationToken).ConfigureAwait(false);
        if (installed is { IsSuccess: true })
        {
            InstalledTags.Clear();
            foreach (string tag in installed.Value)
            {
                InstalledTags.Add(tag);
            }
        }

        Result<string?>? active = await _runtimeManager.GetActiveTagAsync(cancellationToken).ConfigureAwait(false);
        if (active is { IsSuccess: true })
        {
            _state.UpdateActiveRuntimeTag(active.Value);
            SelectedInstalledTag = active.Value;
        }

        Result<LocalLarpInstallation?>? activeInst = await _runtimeManager.GetActiveInstallationAsync(cancellationToken).ConfigureAwait(false);
        if (activeInst is { IsSuccess: true, Value: not null })
        {
            await _state.ApplyInstallationAsync(activeInst.Value, cancellationToken).ConfigureAwait(false);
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
        SetStatus("updates.status_fetching");
        try
        {
            Result<IReadOnlyList<LarpReleaseInfo>> larpRes = await _larpUpdater.FetchReleasesAsync(cancellationToken).ConfigureAwait(false);
            if (larpRes.IsSuccess)
            {
                AvailableReleases.Clear();
                foreach (LarpReleaseInfo rel in larpRes.Value)
                {
                    AvailableReleases.Add(rel);
                }

                SelectedRelease = AvailableReleases.FirstOrDefault();
                SetStatus("updates.status_ready");
            }
            else
            {
                SetRawStatus(larpRes.Error?.Message ?? string.Empty);
            }

            Result<LarpReleaseInfo?>? selfRes = await _selfUpdater.CheckForUpdateAsync(CurrentAppVersion, cancellationToken).ConfigureAwait(false);
            if (selfRes is { IsSuccess: true })
            {
                AvailableSelfUpdate = selfRes.Value;
                SelfUpdateMessage = selfRes.Value is not null
                    ? _localization.Translate(
                        "updates.self_available",
                        new Dictionary<string, string>
                        {
                            ["tag"] = selfRes.Value.TagName,
                            ["title"] = selfRes.Value.Title
                        })
                    : _localization.Translate(
                        "updates.self_up_to_date",
                        new Dictionary<string, string> { ["version"] = CurrentAppVersion.ToString(3) });
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task InstallSelectedReleaseAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy || SelectedRelease is null)
        {
            return;
        }

        IsBusy = true;
        DownloadProgress = 0;
        SetStatus("updates.status_installing");

        try
        {
            Progress<double> progress = new(p => DownloadProgress = p * 100.0);
            Result<string> result = await _larpUpdater.InstallReleaseAsync(SelectedRelease, progress, cancellationToken).ConfigureAwait(false);

            if (result.IsSuccess)
            {
                await RefreshLocalStateAsync(cancellationToken).ConfigureAwait(false);
                _state.NotifyInstallationsChanged();
                SetStatus("updates.status_installed", new Dictionary<string, string> { ["tag"] = SelectedRelease.TagName });
            }
            else
            {
                SetRawStatus(result.Error?.Message ?? string.Empty);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task ActivateSelectedInstalledTagAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(SelectedInstalledTag))
        {
            return;
        }

        Result result = await _runtimeManager.ActivateTagAsync(SelectedInstalledTag, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            _state.UpdateActiveRuntimeTag(SelectedInstalledTag);
            _state.NotifyInstallationsChanged();
            SetStatus("updates.status_rollback_ok", new Dictionary<string, string> { ["tag"] = SelectedInstalledTag });
        }
        else
        {
            SetRawStatus(result.Error?.Message ?? string.Empty);
        }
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
                SelfUpdateMessage = InstallFailedMessage(result.Error?.Message);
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
            SelfUpdateMessage = InstallFailedMessage(result.Error?.Message);
            return;
        }

        SelfUpdateMessage = _localization.Translate(
            "updates.self_installing",
            new Dictionary<string, string> { ["tag"] = AvailableSelfUpdate?.TagName ?? string.Empty });
        _shutdown.RequestShutdown();
    }

    private string InstallFailedMessage(string? error) =>
        _localization.Translate(
            "updates.self_install_failed",
            new Dictionary<string, string> { ["error"] = error ?? string.Empty });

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

    private void RefreshLocalizedFields()
    {
        if (_statusKey is not null)
        {
            StatusMessage = _localization.Translate(_statusKey, _statusArgs);
        }

        OnSelectedReleaseChanged(SelectedRelease);
        if (IsSelfUpdateStaged)
        {
            return;
        }

        SelfUpdateMessage = AvailableSelfUpdate is not null
            ? _localization.Translate(
                "updates.self_available",
                new Dictionary<string, string>
                {
                    ["tag"] = AvailableSelfUpdate.TagName,
                    ["title"] = AvailableSelfUpdate.Title
                })
            : _localization.Translate(
                "updates.self_up_to_date",
                new Dictionary<string, string> { ["version"] = CurrentAppVersion.ToString(3) });
    }
}
