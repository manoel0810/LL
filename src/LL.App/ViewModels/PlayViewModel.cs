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
using LL.Core.Security;
using LL.Core.Runtimes;
using LL.Core.Updates;

namespace LL.App.ViewModels;

public sealed record PreflightIssueDisplay(string Message, PreflightSeverity Severity);

public sealed record GameFileMismatchDisplay(string RelativePath, string Reason);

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
    private readonly IFileHasher _fileHasher;
    private readonly IGameIntegrityService? _gameIntegrity;
    private readonly ILocalizationService _localization;
    private readonly LauncherStateStore _state;
    private bool _isSyncingInstallation;
    private LarpReleaseInfo? _latestLarpRelease;
    private string? _homeFeedRuntimeId;
    private LarpReleaseInfo? _latestSelfRelease;
    private IReadOnlyList<MissingLarpInstallation> _missingInstallations = [];
    private CancellationTokenSource? _integrityCts;
    private CancellationTokenSource? _gameIntegrityCts;
    private TitleIntegrityReport? _pendingTrustReport;
    private string? _sessionTrustedSha256;
    private CancellationTokenSource? _launchCts;
    private CancellationTokenSource? _stopWatchCts;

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
        IFileHasher fileHasher,
        SaveBackupsViewModel saves,
        ILocalizationService localization,
        LauncherStateStore state,
        IGameIntegrityService? gameIntegrity = null)
    {
        ArgumentNullException.ThrowIfNull(hardwareDetector);
        ArgumentNullException.ThrowIfNull(smartPresetEngine);
        ArgumentNullException.ThrowIfNull(processRunner);
        ArgumentNullException.ThrowIfNull(runtimeManager);
        ArgumentNullException.ThrowIfNull(larpUpdater);
        ArgumentNullException.ThrowIfNull(selfUpdater);
        ArgumentNullException.ThrowIfNull(crashAdvisor);
        ArgumentNullException.ThrowIfNull(fileHasher);
        ArgumentNullException.ThrowIfNull(saves);
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(state);

        _hardwareDetector = hardwareDetector;
        _smartPresetEngine = smartPresetEngine;
        _processRunner = processRunner;
        _runtimeManager = runtimeManager;
        _larpUpdater = larpUpdater;
        _selfUpdater = selfUpdater;
        _crashAdvisor = crashAdvisor;
        _fileHasher = fileHasher;
        _gameIntegrity = gameIntegrity;
        Saves = saves;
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
            OnPropertyChanged(nameof(StopButtonText));
            RebuildCarouselSlides();
            RefreshDerivedState();
        };

        RebuildCarouselSlides();
    }

    public ObservableCollection<PreflightIssueDisplay> PreflightIssues { get; } = [];

    /// <summary>Save backup / restore card (disabled while the game runs).</summary>
    public SaveBackupsViewModel Saves { get; }

    public ObservableCollection<HomeNotificationItem> Notifications { get; } = [];

    public ObservableCollection<GameFileMismatchDisplay> GameIntegrityMismatches { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartGameIntegrityCheck))]
    private bool _isVerifyingGameIntegrity;

    [ObservableProperty]
    private double _gameIntegrityProgressPercent;

    [ObservableProperty]
    private string _gameIntegrityProgressText = string.Empty;

    [ObservableProperty]
    private string _gameIntegrityStatusText = string.Empty;

    [ObservableProperty]
    private bool _hasGameIntegrityReport;

    [ObservableProperty]
    private bool _isGameIntegrityValid;

    [ObservableProperty]
    private bool _isGameIntegrityInvalid;

    [ObservableProperty]
    private bool _hasGameIntegrityMismatches;

    [ObservableProperty]
    private string _gameIntegrityButtonText = string.Empty;

    public bool CanStartGameIntegrityCheck => !IsVerifyingGameIntegrity && !IsLaunching && HasExecutable;

    public ObservableCollection<CarouselSlideItem> CarouselSlides { get; } = [];

    public ObservableCollection<LocalLarpInstallation> Installations { get; } = [];

    /// <summary>Set when the active installation's channel does not match this machine's OS or GPU.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRuntimeCompatibilityWarning))]
    private string _runtimeCompatibilityWarning = string.Empty;

    public bool HasRuntimeCompatibilityWarning => !string.IsNullOrEmpty(RuntimeCompatibilityWarning);

    /// <summary><see cref="Installations"/> with the runtime and channel labels their pills show.</summary>
    public ObservableCollection<InstallationChoice> InstallationChoices { get; } = [];

    public InstallationChoice? SelectedInstallationChoice
    {
        get => InstallationChoices.FirstOrDefault(c => Equals(c.Installation, SelectedInstallation));
        set
        {
            if (value is not null)
            {
                SelectedInstallation = value.Installation;
            }
        }
    }

    public event EventHandler<LauncherSection>? NavigateRequested;

    [ObservableProperty]
    private LocalLarpInstallation? _selectedInstallation;

    [ObservableProperty]
    private string _localInstallationPathInput = string.Empty;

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
    private string _cliPreview = string.Empty;

    [ObservableProperty]
    private bool _isCliCopied;

    [ObservableProperty]
    private bool _isDeleteDialogOpen;

    [ObservableProperty]
    private bool _deleteIncludesData;

    [ObservableProperty]
    private string _deleteDialogMessage = string.Empty;

    [ObservableProperty]
    private string _deleteDataLabel = string.Empty;

    [ObservableProperty]
    private LocalLarpInstallation? _pendingDeleteInstallation;

    [ObservableProperty]
    private string _statusMessage;

    [ObservableProperty]
    private bool _canLaunch;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStopGame))]
    private bool _isLaunching;

    /// <summary>The user asked the game to close; the window-close request was sent and LL waits for it to exit.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStopGame))]
    [NotifyPropertyChangedFor(nameof(StopButtonText))]
    private bool _isStopRequested;

    /// <summary>The graceful close did not finish in time (or is unsupported): the next click force-closes larp.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStopGame))]
    [NotifyPropertyChangedFor(nameof(StopButtonText))]
    private bool _isForceStopAvailable;

    /// <summary>How long a graceful close may take before "force close" is offered.</summary>
    public TimeSpan GracefulStopTimeout { get; set; } = TimeSpan.FromSeconds(15);

    public bool CanStopGame => IsLaunching && IsProcessRunning && (!IsStopRequested || IsForceStopAvailable);

    public string StopButtonText => _localization.Translate(
        IsForceStopAvailable ? "play.stop_force" : IsStopRequested ? "play.stop_pending" : "play.stop_cta");

    // Re-evaluate CanLaunch when a session ends; otherwise the Launch button stayed disabled after the game closed.
    partial void OnIsLaunchingChanged(bool value)
    {
        Saves.IsGameRunning = value;
        _state.IsGameRunning = value;
        RefreshDerivedState();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTitleVerified))]
    [NotifyPropertyChangedFor(nameof(IsTitleUnknownSource))]
    [NotifyPropertyChangedFor(nameof(IsTitleUnreadable))]
    private TitleIntegrityStatus _titleIntegrity;

    [ObservableProperty]
    private bool _isCheckingTitleIntegrity;

    [ObservableProperty]
    private bool _isTitleTrustedByUser;

    [ObservableProperty]
    private string _titleActualSha256 = string.Empty;

    [ObservableProperty]
    private string _titleIntegrityPath = string.Empty;

    [ObservableProperty]
    private bool _isTrustDialogOpen;

    [ObservableProperty]
    private bool _trustDialogRemember;

    [ObservableProperty]
    private string _trustDialogMessage = string.Empty;

    public bool IsTitleVerified => TitleIntegrity == TitleIntegrityStatus.Verified;

    public bool IsTitleUnknownSource => TitleIntegrity == TitleIntegrityStatus.UnknownSource;

    public bool IsTitleUnreadable => TitleIntegrity == TitleIntegrityStatus.Unreadable;

    /// <summary>The only digest LL knows to be authentic, shown next to the actual one on a mismatch.</summary>
    public string KnownTitleSha256 => TitleExecutableIntegrity.KnownSha256;

    /// <summary>Maximum larp output lines kept in memory for the output box (the full log stays in logs/play.log).</summary>
    public const int MaxProcessOutputLines = 2000;

    /// <summary>True from the moment larp.exe has a PID until it exits.</summary>
    [ObservableProperty]
    private bool _isProcessRunning;

    [ObservableProperty]
    private int? _processId;

    [ObservableProperty]
    private string _processIdText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOutputCardVisible))]
    private bool _hasProcessOutput;

    [ObservableProperty]
    private bool _isOutputExpanded;

    [ObservableProperty]
    private string _processOutputSummary = string.Empty;

    [ObservableProperty]
    private string _processOutputCountText = string.Empty;

    [ObservableProperty]
    private bool _isOutputCopied;

    /// <summary>Live larp stdout/stderr (ANSI stripped), capped at <see cref="MaxProcessOutputLines"/>.</summary>
    public ObservableCollection<string> ProcessOutputLines { get; } = [];

    public bool IsOutputCardVisible => HasProcessOutput || IsProcessRunning;

    partial void OnIsProcessRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(IsOutputCardVisible));
        OnPropertyChanged(nameof(CanStopGame));
        NotifyHeroState();
    }

    [ObservableProperty]
    private bool _isPreflightClean;

    [ObservableProperty]
    private string _latestReleaseSummary;

    [ObservableProperty]
    private bool _hasNotifications;

    [ObservableProperty]
    private int _notificationCount;

    public bool HasTypedLocalPath => !string.IsNullOrWhiteSpace(LocalInstallationPathInput);

    partial void OnLocalInstallationPathInputChanged(string value) =>
        OnPropertyChanged(nameof(HasTypedLocalPath));

    partial void OnGameExecutablePathChanged(string value)
    {
        // A result about the previous title (e.g. "unknown source, launch cancelled") no longer applies.
        if (!IsLaunching && _statusKey is not null and not "play.status_idle")
        {
            SetStatus("play.status_idle");
        }

        if (!string.Equals(_state.GameExecutablePath, value, StringComparison.Ordinal))
        {
            _state.UpdateGameExecutablePath(value);
        }

        _ = RefreshTitleIntegritySafeAsync();
    }

    partial void OnSelectedInstallationChanged(LocalLarpInstallation? value)
    {
        OnPropertyChanged(nameof(SelectedInstallationChoice));
        OnPropertyChanged(nameof(CanDeleteInstallation));
        if (_isSyncingInstallation || value is null)
        {
            return;
        }

        _ = ActivateInstallationAsync(value);
    }

    /// <summary>Makes a library title the one Play starts.</summary>
    [RelayCommand]
    public void SelectTitle(CarouselSlideItem? title)
    {
        if (title?.LinkedExecutablePath is { Length: > 0 } path)
        {
            GameExecutablePath = path;
            RefreshDerivedState();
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

        GameLibraryEntry? existing = _state.GameLibrary.FirstOrDefault(e =>
            string.Equals(e.ExecutablePath, executablePath.Trim(), StringComparison.OrdinalIgnoreCase));
        string cleanTitle = !string.IsNullOrWhiteSpace(title) ? title.Trim()
            : existing?.Title ?? TitleFromExecutable(executablePath);

        GameLibraryEntry entry = new(
            existing?.Id ?? $"title-{Guid.NewGuid():N}"[..14],
            cleanTitle,
            executablePath.Trim(),
            executablePath.Trim(),
            string.IsNullOrWhiteSpace(coverImagePath) ? null : coverImagePath.Trim(),
            _state.Profile.Console);

        await _state.AddOrUpdateLibraryEntryAsync(entry, cancellationToken).ConfigureAwait(false);
        _state.UpdateGameExecutablePath(entry.ExecutablePath);
        RebuildCarouselSlides();
        RefreshDerivedState();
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

        // Saves are shared by every runtime: the first time, bring a local folder's saves into the shared folder.
        Result<AdoptedLocalSaves?>? adopted = await _runtimeManager.AdoptLocalSavesAsync(cancellationToken).ConfigureAwait(false);
        _adoptedSaves = adopted is { IsSuccess: true } ? adopted.Value : null;
    }

    private AdoptedLocalSaves? _adoptedSaves;

    [RelayCommand]
    public async Task RefreshInstallationsAsync(CancellationToken cancellationToken = default)
    {
        await _state.EnsureRuntimeCatalogAsync(cancellationToken).ConfigureAwait(false);
        Result<IReadOnlyList<LocalLarpInstallation>>? allRes = await _runtimeManager
            .GetInstallationsAsync(cancellationToken)
            .ConfigureAwait(false);

        IReadOnlyDictionary<string, InstallationDiskUsage> sizes = allRes is { IsSuccess: true }
            ? await RuntimeText.MeasureAsync(_runtimeManager, allRes.Value, cancellationToken).ConfigureAwait(false)
            : new Dictionary<string, InstallationDiskUsage>();

        Result<LocalLarpInstallation?>? activeRes = await _runtimeManager
            .GetActiveInstallationAsync(cancellationToken)
            .ConfigureAwait(false);

        void ApplyToUi()
        {
            _isSyncingInstallation = true;
            try
            {
                Installations.Clear();
                InstallationChoices.Clear();
                if (allRes is { IsSuccess: true })
                {
                    foreach (LocalLarpInstallation inst in allRes.Value)
                    {
                        Installations.Add(inst);
                        InstallationChoices.Add(RuntimeText.Describe(
                            _localization, _state.RuntimeCatalog, inst, sizes.TryGetValue(inst.Id, out InstallationDiskUsage? size) ? size : null));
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

        if (SelectedInstallation is not null || _state.ActiveInstallation is not null)
        {
            await _state.ApplyInstallationAsync(SelectedInstallation, cancellationToken).ConfigureAwait(false);
        }

        RefreshDerivedState();
    }

    /// <summary>Opens the delete confirmation for the selected installation (data/ kept unless the user opts in).</summary>
    [RelayCommand]
    public void RequestDeleteInstallation()
    {
        if (SelectedInstallation is not { } target)
        {
            return;
        }

        PendingDeleteInstallation = target;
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
        PendingDeleteInstallation = null;
    }

    [RelayCommand]
    public async Task ConfirmDeleteInstallationAsync(CancellationToken cancellationToken = default)
    {
        if (PendingDeleteInstallation is not { } target)
        {
            return;
        }

        bool deleteData = DeleteIncludesData;
        IsDeleteDialogOpen = false;
        PendingDeleteInstallation = null;

        Result deleted = await _runtimeManager
            .DeleteInstallationAsync(target.Id, deleteData, cancellationToken)
            .ConfigureAwait(false);

        if (deleted is { IsFailure: true })
        {
            SetStatus("runtime.delete_failed", new Dictionary<string, string> { ["message"] = deleted.Error?.Message ?? string.Empty });
            return;
        }

        await RefreshInstallationsAsync(cancellationToken).ConfigureAwait(false);
        _state.NotifyInstallationsChanged();
        SetStatus(
            deleteData ? "runtime.deleted_with_data" : "runtime.deleted_ok",
            new Dictionary<string, string> { ["name"] = target.DisplayName });
    }

    /// <summary>Hashes the current title executable and publishes the result (also used right before launch).</summary>
    public async Task<TitleIntegrityReport> CheckTitleIntegrityAsync(CancellationToken cancellationToken = default)
    {
        string path = string.IsNullOrWhiteSpace(GameExecutablePath)
            ? string.Empty
            : LarpConfigMapper.ResolveTitleExecutable(GameExecutablePath);
        if (path.Length == 0)
        {
            TitleIntegrityReport none = new(string.Empty, TitleIntegrityStatus.NotChecked, null);
            ApplyTitleIntegrity(none);
            return none;
        }

        IsCheckingTitleIntegrity = true;
        try
        {
            Result<string> hash = await _fileHasher.ComputeSha256Async(path, cancellationToken).ConfigureAwait(true);
            TitleIntegrityReport report = TitleExecutableIntegrity.Evaluate(
                path,
                hash.IsSuccess ? hash.Value : null,
                _state.TrustedTitleSha256);
            ApplyTitleIntegrity(report);
            return report;
        }
        finally
        {
            IsCheckingTitleIntegrity = false;
        }
    }

    [RelayCommand]
    public async Task ConfirmTrustAndLaunchAsync(CancellationToken cancellationToken = default)
    {
        TitleIntegrityReport? pending = _pendingTrustReport;
        CloseTrustDialog();
        if (pending?.ActualSha256 is not { } sha)
        {
            return;
        }

        _sessionTrustedSha256 = sha;
        if (TrustDialogRemember)
        {
            _state.TrustTitleSha256(sha);
            IsTitleTrustedByUser = true;
            RefreshDerivedState();
        }

        await LaunchAsync(cancellationToken).ConfigureAwait(true);
    }

    [RelayCommand]
    public void CancelTrust()
    {
        CloseTrustDialog();
        SetStatus("play.status_trust_declined");
    }

    private void OpenTrustDialog(TitleIntegrityReport report)
    {
        _pendingTrustReport = report;
        TrustDialogRemember = false; // Safer default: trust once unless the user opts in to remembering.
        TrustDialogMessage = _localization.Translate(
            "play.trust_message",
            new Dictionary<string, string> { ["path"] = report.ExecutablePath });
        IsTrustDialogOpen = true;
        SetStatus("play.status_trust_required");
    }

    private void CloseTrustDialog()
    {
        IsTrustDialogOpen = false;
        _pendingTrustReport = null;
    }

    private void ApplyTitleIntegrity(TitleIntegrityReport report)
    {
        bool changed = report.Status != TitleIntegrity || report.IsTrustedByUser != IsTitleTrustedByUser;
        TitleIntegrityPath = report.ExecutablePath;
        TitleActualSha256 = report.ActualSha256 ?? string.Empty;
        IsTitleTrustedByUser = report.IsTrustedByUser;
        TitleIntegrity = report.Status;
        if (changed)
        {
            RefreshDerivedState();
        }
    }

    private async Task RefreshTitleIntegritySafeAsync()
    {
        CancellationTokenSource cts = new();
        CancellationTokenSource? previous = Interlocked.Exchange(ref _integrityCts, cts);
        if (previous is not null)
        {
            await previous.CancelAsync().ConfigureAwait(true);
            previous.Dispose();
        }

        try
        {
            await CheckTitleIntegrityAsync(cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // A newer path was picked; its check publishes the result.
        }
    }

    [RelayCommand]
    public void ToggleOutputExpanded() => IsOutputExpanded = !IsOutputExpanded;

    [RelayCommand]
    public void ClearProcessOutput()
    {
        ProcessOutputLines.Clear();
        HasProcessOutput = false;
        ProcessOutputSummary = string.Empty;
        UpdateOutputCountText();
    }

    /// <summary>The buffered output as plain text, for the view's copy-to-clipboard action.</summary>
    public string GetProcessOutputText() => string.Join(Environment.NewLine, ProcessOutputLines);

    /// <summary>Shows a short "copied" confirmation after the view copied the larp output.</summary>
    public async Task MarkOutputCopiedAsync()
    {
        IsOutputCopied = true;
        await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(true);
        IsOutputCopied = false;
    }

    /// <summary>Appends one larp output line (ANSI colours stripped); drops the oldest beyond the cap.</summary>
    public void AppendProcessOutput(string line)
    {
        string clean = ConsoleText.StripAnsi(line);
        if (clean.Length == 0)
        {
            return;
        }

        ProcessOutputLines.Add(clean);
        while (ProcessOutputLines.Count > MaxProcessOutputLines)
        {
            ProcessOutputLines.RemoveAt(0);
        }

        HasProcessOutput = true;
        ProcessOutputSummary = clean;
        UpdateOutputCountText();
    }

    private void OnProcessStarted(int pid)
    {
        ProcessId = pid;
        IsProcessRunning = true;
        ProcessIdText = _localization.Translate(
            "play.running_pid",
            new Dictionary<string, string> { ["pid"] = pid.ToString(CultureInfo.InvariantCulture) });
        SetStatus(
            "play.status_running",
            new Dictionary<string, string> { ["pid"] = pid.ToString(CultureInfo.InvariantCulture) });
    }

    private void UpdateOutputCountText() =>
        ProcessOutputCountText = _localization.Translate(
            "play.output_lines",
            new Dictionary<string, string> { ["count"] = ProcessOutputLines.Count.ToString(CultureInfo.InvariantCulture) });

    /// <summary>Shows a short "copied" confirmation after the view copied <see cref="CliPreview"/> to the clipboard.</summary>
    public async Task MarkCliCopiedAsync()
    {
        IsCliCopied = true;
        await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(true);
        IsCliCopied = false;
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
            string? statusKey = registerRes.Error?.Code switch
            {
                "runtime.dir_not_found" => "runtime.error_dir_not_found",
                "runtime.package_missing_exe" => "runtime.error_missing_exe",
                "runtime.package_incomplete" => "runtime.error_incomplete_package",
                _ => null
            };

            if (statusKey is null)
            {
                SetRawStatus(registerRes.Error?.Message ?? string.Empty);
            }
            else
            {
                SetStatus(statusKey, new Dictionary<string, string> { ["path"] = LocalInstallationPathInput.Trim() });
            }

            return;
        }

        LocalInstallationPathInput = string.Empty;
        await RefreshInstallationsAsync(cancellationToken).ConfigureAwait(false);

        // Say what detection decided, so a folder taken for the wrong runtime is noticed before launching it.
        InstallationChoice detected = RuntimeText.Describe(_localization, _state.RuntimeCatalog, registerRes.Value);
        string runtimeName = _state.RuntimeCatalog?.Find(registerRes.Value.RuntimeId)?.DisplayName ?? detected.RuntimeLabel;
        if (detected.HasChannel)
        {
            SetStatus(
                "runtime.imported_detected_channel",
                new Dictionary<string, string>
                {
                    ["name"] = registerRes.Value.DisplayName,
                    ["runtime"] = runtimeName,
                    ["channel"] = detected.ChannelLabel!
                });
        }
        else
        {
            SetStatus(
                "runtime.imported_detected",
                new Dictionary<string, string> { ["name"] = registerRes.Value.DisplayName, ["runtime"] = runtimeName });
        }
    }

    /// <summary>
    /// Warns when the active installation's channel is not built for this machine (e.g. a LarpCity NVIDIA build on an
    /// AMD card). Launching stays allowed: detection can be wrong and the user may know better.
    /// </summary>
    private void RefreshRuntimeCompatibility()
    {
        string? warning = null;
        if (_state.Hardware is { } hardware &&
            _state.ActiveInstallation is { } installation &&
            _state.RuntimeCatalog?.Find(installation.RuntimeId) is { } runtime)
        {
            RuntimeChannelSpec? channel = runtime.FindChannel(installation.ChannelId) ?? (runtime.Channels.Count == 1 ? runtime.Channels[0] : null);
            if (channel is not null && !RuntimeCatalog.IsCompatible(channel, hardware))
            {
                RuntimeChannelSpec? better = RuntimeCatalog.RecommendChannel(runtime, hardware);
                warning = _localization.Translate(
                    better is null ? "runtime.compat_warning" : "runtime.compat_warning_suggest",
                    new Dictionary<string, string>
                    {
                        ["runtime"] = runtime.DisplayName,
                        ["channel"] = RuntimeText.Channel(_localization, channel),
                        ["gpu"] = hardware.GpuName,
                        ["suggested"] = better is null ? string.Empty : RuntimeText.Channel(_localization, better)
                    });
            }
        }

        RuntimeCompatibilityWarning = warning ?? string.Empty;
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
        // The notice is about the runtime Play uses, not always larp-amd.
        RuntimeManifest? manifest = _state.ResolveActiveRuntime()?.Manifest;
        _homeFeedRuntimeId = manifest?.Id ?? RuntimeIds.LarpAmd;
        Result<IReadOnlyList<LarpReleaseInfo>>? larpRes = manifest is null
            ? await _larpUpdater.FetchReleasesAsync(cancellationToken).ConfigureAwait(false)
            : await _larpUpdater.FetchReleasesAsync(manifest, cancellationToken).ConfigureAwait(false);

        if (larpRes is { IsSuccess: true } && larpRes.Value.Count > 0)
        {
            _latestLarpRelease = larpRes.Value.FirstOrDefault(static r => !r.IsPrerelease) ?? larpRes.Value[0];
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

        _state.UpdateProfile(RecommendForActiveRuntime(_state.Hardware));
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

        Result<LarpInvocationPlan> planResult = await _state.BuildInvocationPlanAsync(GameExecutablePath, cancellationToken).ConfigureAwait(true);
        if (planResult.IsFailure)
        {
            if (planResult.Error?.Code == "config.missing_executable")
            {
                SetStatus("preflight.game_dir_missing");
            }
            else
            {
                // A runtime option the runtime cannot take (e.g. a malformed resolution): say which one.
                SetStatus(
                    "play.status_launch_failed",
                    new Dictionary<string, string> { ["message"] = planResult.Error?.Message ?? string.Empty });
            }

            return;
        }

        // Re-hash right before launching: the file may have been replaced since it was picked.
        SetStatus("play.status_checking_title");
        TitleIntegrityReport integrity = await CheckTitleIntegrityAsync(cancellationToken).ConfigureAwait(true);
        if (integrity.RequiresTrustConfirmation &&
            !string.Equals(integrity.ActualSha256, _sessionTrustedSha256, StringComparison.Ordinal))
        {
            OpenTrustDialog(integrity);
            return;
        }

        IsLaunching = true;
        IsStopRequested = false;
        IsForceStopAvailable = false;
        SetStatus("play.launching");
        ClearProcessOutput();
        ProcessId = null;
        ProcessIdText = string.Empty;
        using CancellationTokenSource launchCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _launchCts = launchCts;
        try
        {
            // Stay on the UI context: every property set below is bound to the view.
            await _state.SaveOptionsIniAsync(launchCts.Token).ConfigureAwait(true);

            Result<LarpRunOutcome> runResult;
            try
            {
                runResult = await _processRunner
                    .RunAsync(
                        tag,
                        planResult.Value,
                        new UiProgress<string>(AppendProcessOutput),
                        new UiProgress<int>(OnProcessStarted),
                        launchCts.Token)
                    .ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (IsForceStopAvailable && !cancellationToken.IsCancellationRequested)
            {
                _state.UpdateLastCrashAdvice(null);
                SetStatus("play.status_force_closed");
                return;
            }

            if (runResult.IsFailure)
            {
                if (runResult.Error?.Code == "runner.title_not_found")
                {
                    SetStatus(
                        "play.status_title_not_found",
                        new Dictionary<string, string>
                        {
                            ["path"] = LarpConfigMapper.ResolveTitleExecutable(GameExecutablePath),
                            ["exe"] = LarpConfigMapper.TitleExecutableName
                        });
                    return;
                }

                if (runResult.Error?.Code == "runner.pwsh_missing")
                {
                    SetStatus("play.status_pwsh_missing");
                    return;
                }

                SetStatus(
                    "play.status_launch_failed",
                    new Dictionary<string, string> { ["message"] = runResult.Error?.Message ?? string.Empty });
                return;
            }

            LarpRunOutcome outcome = runResult.Value;
            if (IsStopRequested)
            {
                // Closed on the user's request: not a crash, whatever code the title returned on shutdown.
                _state.UpdateLastCrashAdvice(null);
                SetStatus(
                    "play.status_closed_by_user",
                    new Dictionary<string, string> { ["exitCode"] = outcome.ExitCode.ToString(CultureInfo.InvariantCulture) });
            }
            else if (outcome.ExitCode == 0)
            {
                _state.UpdateLastCrashAdvice(null);
                SetStatus("play.status_exited_ok");
            }
            else
            {
                CrashAdvice advice = await _state.AnalyzeCrashAsync(outcome.ExitCode, outcome.LastErrorLine, launchCts.Token).ConfigureAwait(true)
                    ?? _crashAdvisor.Analyze(outcome.ExitCode, outcome.LastErrorLine);
                _state.UpdateLastCrashAdvice(advice);
                SetStatus(
                    "play.status_exited_error_detail",
                    new Dictionary<string, string>
                    {
                        ["exitCode"] = outcome.ExitCode.ToString(CultureInfo.InvariantCulture),
                        ["detail"] = outcome.LastErrorLine ?? "-",
                        ["log"] = outcome.LogFilePath ?? "-"
                    });
            }
        }
        finally
        {
            _launchCts = null;
            CancelStopWatch();
            IsProcessRunning = false;
            IsStopRequested = false;
            IsForceStopAvailable = false;
            IsLaunching = false;
        }
    }

    /// <summary>
    /// "Fechar jogo": first asks larp to close its window (clean exit, no kill); if it is still running after
    /// <see cref="GracefulStopTimeout"/> (or there is no window to close) the button turns into "force close".
    /// </summary>
    [RelayCommand]
    public async Task StopGameAsync()
    {
        if (!IsLaunching)
        {
            return;
        }

        if (IsForceStopAvailable)
        {
            SetStatus("play.status_force_closing");
            if (_launchCts is { } cts)
            {
                await cts.CancelAsync().ConfigureAwait(true);
            }

            return;
        }

        if (IsStopRequested || ProcessId is not { } pid)
        {
            return;
        }

        IsStopRequested = true;
        SetStatus("play.status_closing");
        Result close = await _processRunner.RequestCloseAsync(pid).ConfigureAwait(true);
        if (close.IsFailure)
        {
            IsForceStopAvailable = true;
            SetStatus("play.status_close_unsupported");
            return;
        }

        if (!IsLaunching)
        {
            return; // Exited immediately.
        }

        // Watch in the background so the command finishes now (a still-running AsyncRelayCommand would keep the
        // button disabled); the watch is cancelled when the session ends.
        CancelStopWatch();
        CancellationTokenSource watch = new();
        _stopWatchCts = watch;
        _ = WatchGracefulStopAsync(watch.Token);
    }

    private async Task WatchGracefulStopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(GracefulStopTimeout, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return; // The game exited in time.
        }

        if (IsLaunching && IsStopRequested && !IsForceStopAvailable)
        {
            IsForceStopAvailable = true;
            SetStatus("play.status_close_timeout");
        }
    }

    private void CancelStopWatch()
    {
        CancellationTokenSource? watch = Interlocked.Exchange(ref _stopWatchCts, null);
        if (watch is not null)
        {
            watch.Cancel();
            watch.Dispose();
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
        RefreshRuntimeCompatibility();
        if (!string.Equals(GameExecutablePath, _state.GameExecutablePath, StringComparison.Ordinal))
        {
            GameExecutablePath = _state.GameExecutablePath;
        }

        HardwareProfile? hw = _state.Hardware;
        PreflightReport? report = null;
        if (hw is not null)
        {
            CpuSummary = $"{hw.CpuName} ({hw.CpuLogicalCores})";
            GpuSummary = $"{hw.GpuName} · {hw.VramGb:0.#} GB";
            MemorySummary = $"{hw.TotalCommitHeadroomGb:0.#} GB";
            DriverSummary = hw.DriverVersion ?? hw.PciDeviceId ?? "-";

            bool hasGameExe = !string.IsNullOrWhiteSpace(_state.GameExecutablePath);
            bool hasRuntime = !string.IsNullOrWhiteSpace(_state.ActiveRuntimeTag);
            report = _smartPresetEngine.EvaluatePreflight(hw, hasGameExe, hasRuntime);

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
        RefreshGameIntegrityPresentation();

        string exeForPreview = string.IsNullOrWhiteSpace(_state.GameExecutablePath)
            ? $"<{LarpConfigMapper.TitleExecutableName}>"
            : _state.GameExecutablePath;
        Result<LarpInvocationPlan> previewPlan = _state.BuildInvocationPlan(exeForPreview);
        if (previewPlan.IsSuccess)
        {
            string larpExe = _state.ActiveInstallation?.ExecutablePath ?? "larp.exe";
            CliPreview = LarpConfigMapper.FormatCommandLine(larpExe, previewPlan.Value.Arguments);
        }

        RefreshPresentation(hw, report);
    }

    /// <summary>The active runtime's own preset (LarpCity's VRAM table differs from larp-amd's).</summary>
    private LaunchProfile RecommendForActiveRuntime(HardwareProfile hardware) =>
        _state.ResolveActiveRuntime() is { } runtime
            ? runtime.Adapter.RecommendProfile(runtime.Manifest, hardware, _state.Profile)
            : _smartPresetEngine.RecommendProfile(hardware, _state.Profile);

    private void RefreshReleaseAndNotificationsFeed()
    {
        Notifications.Clear();

        if (_latestLarpRelease is not null)
        {
            LatestReleaseSummary = _latestLarpRelease.Title;
            ChangelogAnalysis analysis = ChangelogParser.Analyze(_latestLarpRelease.BodyMarkdown);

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
            LatestReleaseSummary = _localization.Translate("home.releases_none");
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

        if (_adoptedSaves is { } adoptedSaves)
        {
            Notifications.Add(new HomeNotificationItem(
                _localization.Translate(
                    "home.notif_saves_adopted",
                    new Dictionary<string, string>
                    {
                        ["name"] = adoptedSaves.FolderName,
                        ["count"] = adoptedSaves.FileCount.ToString(CultureInfo.InvariantCulture)
                    }),
                PreflightSeverity.Info,
                LauncherSection.Play));
        }

        foreach (MissingLarpInstallation missing in _missingInstallations)
        {
            Notifications.Add(new HomeNotificationItem(
                _localization.Translate(
                    missing switch
                    {
                        { IsManaged: true } => "home.notif_installation_missing_managed",
                        { Reason: MissingInstallationReason.InvalidPackage } => "home.notif_installation_invalid_local",
                        _ => "home.notif_installation_missing_local"
                    },
                    new Dictionary<string, string> { ["name"] = missing.DisplayName, ["path"] = missing.RootPath }),
                PreflightSeverity.Warning,
                LauncherSection.Play));
        }

        if (TitleIntegrity == TitleIntegrityStatus.UnknownSource && !IsTitleTrustedByUser)
        {
            Notifications.Add(new HomeNotificationItem(
                _localization.Translate("home.notif_title_unknown_source"),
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

    [RelayCommand]
    public async Task VerifyGameIntegrityAsync(CancellationToken cancellationToken = default)
    {
        if (_gameIntegrity is null || IsVerifyingGameIntegrity || string.IsNullOrWhiteSpace(GameExecutablePath))
        {
            return;
        }

        _gameIntegrityCts?.Cancel();
        _gameIntegrityCts?.Dispose();
        _gameIntegrityCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken ct = _gameIntegrityCts.Token;

        IsVerifyingGameIntegrity = true;
        GameIntegrityProgressPercent = 0;
        GameIntegrityProgressText = string.Empty;
        try
        {
            Progress<GameIntegrityProgress> progress = new(p =>
            {
                void Apply()
                {
                    GameIntegrityProgressPercent = p.Percentage;
                    GameIntegrityProgressText = _localization.Translate(
                        "play.game_integrity_progress",
                        new Dictionary<string, string>
                        {
                            ["percent"] = p.Percentage.ToString("0.0", CultureInfo.CurrentCulture),
                            ["completed"] = p.CompletedFiles.ToString(CultureInfo.InvariantCulture),
                            ["total"] = p.TotalFiles.ToString(CultureInfo.InvariantCulture),
                            ["file"] = p.CurrentFile
                        });
                }

                if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
                {
                    Dispatcher.UIThread.Post(Apply);
                }
                else
                {
                    Apply();
                }
            });

            Result<GameIntegrityReport> result = await Task.Run(
                () => _gameIntegrity.VerifyAsync(GameExecutablePath, progress, ct),
                ct).ConfigureAwait(true);

            if (result.IsSuccess)
            {
                _state.UpdateGameIntegrityReport(result.Value);
                RefreshGameIntegrityPresentation();
            }
            else
            {
                GameIntegrityStatusText = result.Error?.Message ?? string.Empty;
                IsGameIntegrityValid = false;
                IsGameIntegrityInvalid = true;
            }
        }
        catch (OperationCanceledException)
        {
            GameIntegrityStatusText = _localization.Translate("play.game_integrity_cancelled");
        }
        finally
        {
            IsVerifyingGameIntegrity = false;
        }
    }

    [RelayCommand]
    public void CancelGameIntegrity() => _gameIntegrityCts?.Cancel();

    private void RefreshGameIntegrityPresentation()
    {
        OnPropertyChanged(nameof(CanStartGameIntegrityCheck));
        GameIntegrityReport? report = _state.LastGameIntegrityReport;
        GameIntegrityMismatches.Clear();

        if (report is null)
        {
            HasGameIntegrityReport = false;
            IsGameIntegrityValid = false;
            IsGameIntegrityInvalid = false;
            HasGameIntegrityMismatches = false;
            GameIntegrityStatusText = _localization.Translate("play.game_integrity_never");
            GameIntegrityButtonText = _localization.Translate("play.game_integrity_check_button");
            return;
        }

        HasGameIntegrityReport = true;
        GameIntegrityButtonText = _localization.Translate("play.game_integrity_recheck_button");
        string dateText = report.CheckedAtUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

        if (report.IsValid)
        {
            IsGameIntegrityValid = true;
            IsGameIntegrityInvalid = false;
            HasGameIntegrityMismatches = false;
            GameIntegrityStatusText = _localization.Translate(
                "play.game_integrity_ok",
                new Dictionary<string, string>
                {
                    ["verified"] = report.VerifiedFiles.ToString(CultureInfo.InvariantCulture),
                    ["total"] = report.TotalFiles.ToString(CultureInfo.InvariantCulture),
                    ["date"] = dateText
                });
            return;
        }

        IsGameIntegrityValid = false;
        IsGameIntegrityInvalid = true;
        GameIntegrityStatusText = _localization.Translate(
            "play.game_integrity_mismatch",
            new Dictionary<string, string>
            {
                ["count"] = report.Mismatches.Count.ToString(CultureInfo.InvariantCulture),
                ["verified"] = report.VerifiedFiles.ToString(CultureInfo.InvariantCulture),
                ["total"] = report.TotalFiles.ToString(CultureInfo.InvariantCulture),
                ["date"] = dateText
            });

        foreach (GameFileMismatch mismatch in report.Mismatches)
        {
            string reasonKey = mismatch.Kind switch
            {
                GameFileIssueKind.Missing => "play.game_integrity_issue_missing",
                GameFileIssueKind.SizeMismatch => "play.game_integrity_issue_size",
                GameFileIssueKind.HashMismatch => "play.game_integrity_issue_hash",
                _ => "play.game_integrity_issue_unreadable"
            };
            GameIntegrityMismatches.Add(new GameFileMismatchDisplay(mismatch.RelativePath, _localization.Translate(reasonKey)));
        }

        HasGameIntegrityMismatches = GameIntegrityMismatches.Count > 0;
    }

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

    /// <summary>The user's titles (cover + executable); the bundled art is only the hero's fallback background.</summary>
    private void RebuildCarouselSlides()
    {
        CarouselSlides.Clear();
        foreach (GameLibraryEntry entry in _state.GameLibrary)
        {
            CarouselSlides.Add(new CarouselSlideItem(
                entry.Id,
                entry.Title,
                entry.Subtitle,
                _localization.Translate("carousel.custom_title_badge"),
                TryLoadLocalBitmap(entry.CoverImagePath) ?? DefaultHeroImage(),
                entry.ExecutablePath));
        }

        OnPropertyChanged(nameof(HasLibraryTitles));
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
