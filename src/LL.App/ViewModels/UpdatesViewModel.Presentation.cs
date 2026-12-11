using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LL.Core.Runtimes;
using LL.Core.Updates;

namespace LL.App.ViewModels;

/// <summary>
/// What the Updates screen shows: the installed list with its "in use" row, the release list with what the user
/// already has of each version, one context-aware action for the selected version, and statuses split between the
/// release list (fetching, nothing found, errors) and the action that was just taken (installing, installed, failed).
/// </summary>
public sealed partial class UpdatesViewModel
{
    /// <summary>Statuses about the release list itself; every other status belongs to an install or activation.</summary>
    private static readonly HashSet<string> ListStatusKeys = new(StringComparer.Ordinal)
    {
        "updates.status_ready",
        "updates.status_fetching",
        "updates.status_no_releases",
        "updates.status_only_prereleases",
        "updates.status_no_runtimes",
        "updates.error_rate_limited"
    };

    private static readonly HashSet<string> SuccessStatusKeys = new(StringComparer.Ordinal)
    {
        "updates.status_installed",
        "updates.status_rollback_ok"
    };

    private string? _activeInstallationId;
    private bool _rawStatusIsList;
    private bool _isSyncingReleaseItem;

    public ObservableCollection<InstalledRow> InstalledRows { get; } = [];

    public ObservableCollection<ReleaseChoice> ReleaseItems { get; } = [];

    [ObservableProperty]
    private ReleaseChoice? _selectedReleaseItem;

    /// <summary>A version is being downloaded, verified and installed (the list and filters are locked meanwhile).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeSelection))]
    private bool _isInstalling;

    /// <summary>The release list is being fetched.</summary>
    [ObservableProperty]
    private bool _isFetching;

    /// <summary>The selected version has a package for the effective channel.</summary>
    [ObservableProperty]
    private bool _hasPackage;

    public bool HasInstalledRows => InstalledRows.Count > 0;

    public bool HasReleaseItems => ReleaseItems.Count > 0;

    public bool CanChangeSelection => !IsInstalling;

    public bool CanInstallSelected => !IsBusy && HasPackage && !IsChecksumMissing && SelectedReleaseItem is { IsInstalled: false };

    public bool CanUseSelectedRelease => !IsBusy && SelectedReleaseItem is { IsInstalled: true, IsActive: false };

    public bool IsSelectedReleaseActive => SelectedReleaseItem?.IsActive == true;

    public string InstallButtonText => SelectedReleaseItem switch
    {
        { IsInstalled: true } => _localization.Translate("updates.already_installed"),
        { } item => _localization.Translate(
            UseUpdatePackage ? "updates.update_to_tag" : "updates.install_tag",
            new Dictionary<string, string> { ["tag"] = item.TagName }),
        null => _localization.Translate("updates.install_tag", new Dictionary<string, string> { ["tag"] = string.Empty })
    };

    public string SelectedReleaseDateText => SelectedReleaseItem is { } item
        ? _localization.Translate("updates.release_published", new Dictionary<string, string> { ["date"] = item.DateText })
        : string.Empty;

    /// <summary>The release's own title, when it says more than its tag.</summary>
    public string SelectedReleaseTitle =>
        SelectedRelease is { } release && !string.Equals(release.Title.Trim(), release.TagName, StringComparison.OrdinalIgnoreCase)
            ? release.Title.Trim()
            : string.Empty;

    public bool HasSelectedReleaseTitle => SelectedReleaseTitle.Length > 0;

    private bool IsListStatus => _statusKey is null ? _rawStatusIsList : ListStatusKeys.Contains(_statusKey);

    /// <summary>Result of the last install or activation, shown next to the action button.</summary>
    public bool HasActionStatus => !IsListStatus && !string.IsNullOrEmpty(StatusMessage);

    public bool IsActionStatusSuccess => HasActionStatus && _statusKey is not null && SuccessStatusKeys.Contains(_statusKey);

    public bool IsActionStatusError => HasActionStatus && (_statusKey is null || _statusKey.StartsWith("updates.error_", StringComparison.Ordinal));

    public bool IsActionStatusProgress => HasActionStatus && !IsActionStatusSuccess && !IsActionStatusError;

    /// <summary>What the empty release list says: fetching, nothing in this channel, only RCs, an error, or "not loaded yet".</summary>
    public string ReleaseListMessage =>
        IsListStatus && _statusKey != "updates.status_ready" && !string.IsNullOrEmpty(StatusMessage)
            ? StatusMessage
            : _localization.Translate(HasFetchedReleases ? "updates.status_no_releases" : "updates.list_not_loaded");

    /// <summary>A list problem (rate limit, offline) while older results are still shown.</summary>
    public bool HasListNotice =>
        HasReleaseItems && IsListStatus && _statusKey is not ("updates.status_ready" or "updates.status_fetching")
        && !string.IsNullOrEmpty(StatusMessage);

    public bool IsCacheImpactKnown => HasSelectedRelease && !IsCacheImpactUnknown;

    public string SelfUpdateVersionText =>
        _localization.Translate("app.version_tag", new Dictionary<string, string> { ["version"] = CurrentAppVersion.ToString(3) });

    /// <summary>"Baixar atualização do LL" only while there is a newer LL that is not downloaded or downloading.</summary>
    public bool CanStageSelfUpdate => AvailableSelfUpdate is not null && !IsSelfUpdateStaged && !IsSelfUpdateDownloading;

    partial void OnAvailableSelfUpdateChanged(LarpReleaseInfo? value) => OnPropertyChanged(nameof(CanStageSelfUpdate));

    partial void OnStagedSelfUpdatePathChanged(string? value) => OnPropertyChanged(nameof(CanStageSelfUpdate));

    partial void OnIsSelfUpdateDownloadingChanged(bool value) => OnPropertyChanged(nameof(CanStageSelfUpdate));

    partial void OnSelectedReleaseItemChanged(ReleaseChoice? value)
    {
        if (!_isSyncingReleaseItem && value is not null && !ReferenceEquals(value.Release, SelectedRelease))
        {
            SelectedRelease = value.Release;
        }

        NotifySelectionState();
    }

    partial void OnIsBusyChanged(bool value) => NotifySelectionState();

    partial void OnHasPackageChanged(bool value) => NotifySelectionState();

    partial void OnIsChecksumMissingChanged(bool value) => NotifySelectionState();

    /// <summary>Activates one row of the installed list (the old "Ativar / Rollback").</summary>
    [RelayCommand]
    public async Task UseInstallationAsync(InstalledRow? row)
    {
        if (row is null || row.IsActive || IsBusy)
        {
            return;
        }

        SelectedInstalled = row.Choice;
        await ActivateSelectedInstalledAsync().ConfigureAwait(true);
    }

    /// <summary>Switches Play to the selected version when it is installed but not in use.</summary>
    [RelayCommand]
    public async Task UseSelectedReleaseAsync()
    {
        if (SelectedReleaseItem is not { IsInstalled: true, IsActive: false } item || InstalledIdFor(item.Release) is not { } id)
        {
            return;
        }

        await UseInstallationAsync(InstalledRows.FirstOrDefault(r => string.Equals(r.Choice.Installation.Id, id, StringComparison.OrdinalIgnoreCase)))
            .ConfigureAwait(true);
    }

    private void NotifySelectionState()
    {
        OnPropertyChanged(nameof(CanInstallSelected));
        OnPropertyChanged(nameof(CanUseSelectedRelease));
        OnPropertyChanged(nameof(IsSelectedReleaseActive));
        OnPropertyChanged(nameof(InstallButtonText));
        OnPropertyChanged(nameof(SelectedReleaseDateText));
        OnPropertyChanged(nameof(SelectedReleaseTitle));
        OnPropertyChanged(nameof(HasSelectedReleaseTitle));
        OnPropertyChanged(nameof(IsCacheImpactKnown));
    }

    private void NotifyStatusState()
    {
        OnPropertyChanged(nameof(HasActionStatus));
        OnPropertyChanged(nameof(IsActionStatusSuccess));
        OnPropertyChanged(nameof(IsActionStatusError));
        OnPropertyChanged(nameof(IsActionStatusProgress));
        OnPropertyChanged(nameof(ReleaseListMessage));
        OnPropertyChanged(nameof(HasListNotice));
    }

    private void RebuildInstalledRows()
    {
        InstalledRows.Clear();
        foreach (InstallationChoice choice in InstalledInstallations)
        {
            InstalledRows.Add(new InstalledRow(choice, string.Equals(choice.Installation.Id, _activeInstallationId, StringComparison.OrdinalIgnoreCase)));
        }

        OnPropertyChanged(nameof(HasInstalledRows));
    }

    /// <summary>The managed installation id this release would have in the effective channel, if it can be built.</summary>
    private string? InstalledIdFor(LarpReleaseInfo release) =>
        SelectedRuntime?.Manifest is { } runtime && EffectiveChannel is { } channel && !string.IsNullOrWhiteSpace(release.TagName)
            ? ManagedInstallationIds.Create(runtime, channel, release.TagName)
            : null;

    private void RebuildReleaseItems()
    {
        _isSyncingReleaseItem = true;
        try
        {
            ReleaseItems.Clear();
            LarpReleaseInfo? latest = AvailableReleases.FirstOrDefault(static r => !r.IsPrerelease) ?? AvailableReleases.FirstOrDefault();
            CultureInfo culture = DisplayCulture();
            foreach (LarpReleaseInfo release in AvailableReleases)
            {
                string? id = InstalledIdFor(release);
                bool installed = id is not null && _installations.Any(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
                bool active = installed && string.Equals(id, _activeInstallationId, StringComparison.OrdinalIgnoreCase);
                ReleaseItems.Add(new ReleaseChoice(
                    release,
                    release.PublishedAt.ToLocalTime().ToString("d MMM yyyy", culture),
                    installed,
                    active,
                    ReferenceEquals(release, latest)));
            }

            SelectedReleaseItem = ReleaseItems.FirstOrDefault(i => ReferenceEquals(i.Release, SelectedRelease));
        }
        finally
        {
            _isSyncingReleaseItem = false;
        }

        OnPropertyChanged(nameof(HasReleaseItems));
        NotifySelectionState();
        NotifyStatusState();
    }

    private void SyncSelectedReleaseItem()
    {
        _isSyncingReleaseItem = true;
        try
        {
            SelectedReleaseItem = ReleaseItems.FirstOrDefault(i => ReferenceEquals(i.Release, SelectedRelease));
        }
        finally
        {
            _isSyncingReleaseItem = false;
        }

        NotifySelectionState();
    }

    private CultureInfo DisplayCulture()
    {
        try
        {
            return CultureInfo.GetCultureInfo(_localization.CurrentLocaleCode);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }
}
