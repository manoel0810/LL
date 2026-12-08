using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LL.App.Services;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Localization;
using LL.Core.Saves;
using LL.Core.Updates;

namespace LL.App.ViewModels;

/// <summary>One backup row in the Play "Saves" card.</summary>
public sealed record SaveBackupItem(SaveBackupInfo Info, string Title, string Details, bool IsAutomatic);

/// <summary>Backs up / restores the saves of the active larp installation (<c>LARP_DATA_DIR</c>).</summary>
public sealed partial class SaveBackupsViewModel : ViewModelBase
{
    private enum PendingAction
    {
        None,
        Restore,
        Delete
    }

    private readonly ISaveBackupService _backups;
    private readonly IPlatformShell _shell;
    private readonly ILocalizationService _localization;
    private readonly LauncherStateStore _state;
    private PendingAction _pendingAction;
    private SaveBackupItem? _pendingItem;
    private string? _statusKey;
    private IReadOnlyDictionary<string, string>? _statusArgs;

    public SaveBackupsViewModel(
        ISaveBackupService backups,
        IPlatformShell shell,
        ILocalizationService localization,
        LauncherStateStore state)
    {
        ArgumentNullException.ThrowIfNull(backups);
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(state);

        _backups = backups;
        _shell = shell;
        _localization = localization;
        _state = state;

        _state.StateChanged += (_, _) => OnPropertyChanged(nameof(CanModify));
        _localization.CurrentLocaleChanged += (_, _) =>
        {
            if (_statusKey is not null)
            {
                StatusMessage = _localization.Translate(_statusKey, _statusArgs);
            }

            RebuildItems(Backups.Select(static b => b.Info).ToList());
        };
    }

    public ObservableCollection<SaveBackupItem> Backups { get; } = [];

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanModify))]
    private bool _isBusy;

    /// <summary>Set by Play while larp runs: saves must not be swapped under a running game.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanModify))]
    private bool _isGameRunning;

    [ObservableProperty]
    private bool _hasBackups;

    [ObservableProperty]
    private string _summary = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isConfirmDialogOpen;

    [ObservableProperty]
    private string _confirmDialogTitle = string.Empty;

    [ObservableProperty]
    private string _confirmDialogMessage = string.Empty;

    [ObservableProperty]
    private string _confirmDialogAction = string.Empty;

    public bool CanModify => !IsBusy && !IsGameRunning && _state.ActiveInstallation is not null;

    [RelayCommand]
    public void ToggleExpanded() => IsExpanded = !IsExpanded;

    [RelayCommand]
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        Result<IReadOnlyList<SaveBackupInfo>> listed = await _backups.ListAsync(cancellationToken).ConfigureAwait(true);
        RunOnUi(() =>
        {
            if (listed.IsFailure)
            {
                SetStatus("saves.status_failed", new Dictionary<string, string> { ["message"] = listed.Error?.Message ?? string.Empty });
                return;
            }

            RebuildItems(listed.Value);
        });
    }

    [RelayCommand]
    public async Task CreateBackupAsync(CancellationToken cancellationToken = default)
    {
        if (!CanModify || _state.ActiveInstallation is not { } installation)
        {
            return;
        }

        IsBusy = true;
        try
        {
            Result<SaveBackupInfo> created = await _backups
                .CreateAsync(installation.DataDirectoryPath, installation.DisplayName, SaveBackupKind.Manual, cancellationToken)
                .ConfigureAwait(true);
            if (created.IsFailure)
            {
                SetStatus(
                    created.Error?.Code == "backup.nothing_to_save" ? "saves.status_nothing" : "saves.status_failed",
                    new Dictionary<string, string>
                    {
                        ["path"] = installation.DataDirectoryPath,
                        ["message"] = created.Error?.Message ?? string.Empty
                    });
                return;
            }

            SetStatus("saves.status_created", new Dictionary<string, string> { ["count"] = Count(created.Value.FileCount) });
            await RefreshAsync(cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void RequestRestore(SaveBackupItem? item)
    {
        if (item is null || !CanModify || _state.ActiveInstallation is not { } installation)
        {
            return;
        }

        OpenConfirm(
            PendingAction.Restore,
            item,
            "saves.restore_title",
            _localization.Translate(
                "saves.restore_message",
                new Dictionary<string, string> { ["date"] = item.Title, ["path"] = installation.DataDirectoryPath }),
            "saves.restore_confirm");
    }

    [RelayCommand]
    public void RequestDelete(SaveBackupItem? item)
    {
        if (item is null || IsBusy)
        {
            return;
        }

        OpenConfirm(
            PendingAction.Delete,
            item,
            "saves.delete_title",
            _localization.Translate("saves.delete_message", new Dictionary<string, string> { ["date"] = item.Title }),
            "saves.delete_confirm");
    }

    [RelayCommand]
    public void CancelConfirm()
    {
        IsConfirmDialogOpen = false;
        _pendingAction = PendingAction.None;
        _pendingItem = null;
    }

    [RelayCommand]
    public async Task ConfirmAsync(CancellationToken cancellationToken = default)
    {
        PendingAction action = _pendingAction;
        SaveBackupItem? item = _pendingItem;
        CancelConfirm();
        if (item is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            if (action == PendingAction.Delete)
            {
                Result deleted = await _backups.DeleteAsync(item.Info.FilePath, cancellationToken).ConfigureAwait(true);
                SetStatus(
                    deleted.IsSuccess ? "saves.status_deleted" : "saves.status_failed",
                    new Dictionary<string, string> { ["message"] = deleted.Error?.Message ?? string.Empty });
            }
            else if (action == PendingAction.Restore && !IsGameRunning && _state.ActiveInstallation is { } installation)
            {
                await RestoreCoreAsync(item, installation, cancellationToken).ConfigureAwait(true);
            }

            await RefreshAsync(cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task OpenFolderAsync(CancellationToken cancellationToken = default)
    {
        string? folder = Backups.Count > 0 ? Path.GetDirectoryName(Backups[0].Info.FilePath) : null;
        if (folder is not null)
        {
            await _shell.RevealPathAsync(folder, cancellationToken).ConfigureAwait(true);
        }
    }

    private async Task RestoreCoreAsync(SaveBackupItem item, LocalLarpInstallation installation, CancellationToken cancellationToken)
    {
        // Safety net: keep the current saves before replacing them (nothing to keep is fine).
        Result<SaveBackupInfo> safety = await _backups
            .CreateAsync(installation.DataDirectoryPath, installation.DisplayName, SaveBackupKind.BeforeRestore, cancellationToken)
            .ConfigureAwait(true);
        if (safety.IsFailure && safety.Error?.Code != "backup.nothing_to_save")
        {
            SetStatus("saves.status_failed", new Dictionary<string, string> { ["message"] = safety.Error?.Message ?? string.Empty });
            return;
        }

        Result restored = await _backups
            .RestoreAsync(item.Info.FilePath, installation.DataDirectoryPath, cancellationToken)
            .ConfigureAwait(true);
        if (restored.IsFailure)
        {
            SetStatus("saves.status_failed", new Dictionary<string, string> { ["message"] = restored.Error?.Message ?? string.Empty });
            return;
        }

        SetStatus(
            safety.IsSuccess ? "saves.status_restored_with_safety" : "saves.status_restored",
            new Dictionary<string, string> { ["date"] = item.Title });
    }

    private void OpenConfirm(PendingAction action, SaveBackupItem item, string titleKey, string message, string actionKey)
    {
        _pendingAction = action;
        _pendingItem = item;
        ConfirmDialogTitle = _localization.Translate(titleKey);
        ConfirmDialogMessage = message;
        ConfirmDialogAction = _localization.Translate(actionKey);
        IsConfirmDialogOpen = true;
    }

    private void RebuildItems(IReadOnlyList<SaveBackupInfo> backups)
    {
        CultureInfo culture = ResolveCulture();
        Backups.Clear();
        foreach (SaveBackupInfo info in backups)
        {
            string title = info.CreatedAt.ToLocalTime().ToString("g", culture);
            string details = _localization.Translate(
                info.Kind == SaveBackupKind.BeforeRestore ? "saves.item_details_auto" : "saves.item_details",
                new Dictionary<string, string>
                {
                    ["name"] = info.InstallationName,
                    ["count"] = Count(info.FileCount),
                    ["size"] = FormatSize(info.SizeBytes, culture)
                });
            Backups.Add(new SaveBackupItem(info, title, details, info.Kind == SaveBackupKind.BeforeRestore));
        }

        HasBackups = Backups.Count > 0;
        Summary = HasBackups
            ? _localization.Translate(
                "saves.summary",
                new Dictionary<string, string> { ["count"] = Count(Backups.Count), ["date"] = Backups[0].Title })
            : _localization.Translate("saves.summary_none");
    }

    private CultureInfo ResolveCulture()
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

    /// <summary>Startup refresh may resume off the UI thread; bound collections must change on it.</summary>
    private static void RunOnUi(Action action)
    {
        if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(action);
            return;
        }

        action();
    }

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string FormatSize(long bytes, CultureInfo culture) => bytes switch
    {
        >= 1024 * 1024 => (bytes / 1024d / 1024d).ToString("0.0", culture) + " MB",
        >= 1024 => (bytes / 1024d).ToString("0", culture) + " KB",
        _ => bytes.ToString(culture) + " B"
    };

    private void SetStatus(string key, IReadOnlyDictionary<string, string>? args = null)
    {
        _statusKey = key;
        _statusArgs = args;
        StatusMessage = _localization.Translate(key, args);
    }
}
