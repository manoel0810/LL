using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LL.App.Services;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Diagnostics;
using LL.Core.Localization;
using LL.Core.Runtimes;
using LL.Infrastructure.System;

namespace LL.App.ViewModels;

/// <summary>
/// Diagnostics: the last session's crash advice with the fix it points to, a sanitized log bundle for bug reports,
/// and the troubleshooting overrides of the active runtime (only those that runtime actually reads).
/// </summary>
public sealed partial class DiagnosticsViewModel : ViewModelBase
{
    private const string AmdLeaveOutDefault = "default";

    private readonly LauncherStateStore _state;
    private readonly ILogBundler _logBundler;
    private readonly IPlatformShell _shell;
    private readonly ILocalizationService _localization;
    private readonly WorkspacePaths _paths;
    private string? _optionsLocale;
    private bool _isSyncing;

    public DiagnosticsViewModel(
        LauncherStateStore state,
        ILogBundler logBundler,
        IPlatformShell shell,
        ILocalizationService localization,
        WorkspacePaths paths)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(logBundler);
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(paths);

        _state = state;
        _logBundler = logBundler;
        _shell = shell;
        _localization = localization;
        _paths = paths;

        _state.StateChanged += (_, _) => SyncFromState();
        _localization.CurrentLocaleChanged += (_, _) =>
        {
            _optionsLocale = null;
            SyncFromState();
        };
        SyncFromState();
    }

    /// <summary>Asks the shell to open another section (Updates, from a crash advice).</summary>
    public event EventHandler<LauncherSection>? NavigateRequested;

    [ObservableProperty]
    private RuntimeBadge _activeRuntime = new(RuntimeIds.LarpAmd, RuntimeIds.LarpAmd, null);

    [ObservableProperty]
    private IReadOnlyList<OptionChoice<ShaderWaveWidth>> _waveWidthOptions = [];

    [ObservableProperty]
    private IReadOnlyList<OptionChoice<ShaderCompileThreads>> _compileThreadOptions = [];

    public OptionChoice<ShaderWaveWidth>? SelectedWaveWidthChoice
    {
        get => WaveWidthOptions.FirstOrDefault(c => c.Value == SelectedWaveWidth);
        set => SelectedWaveWidth = value?.Value ?? SelectedWaveWidth;
    }

    public OptionChoice<ShaderCompileThreads>? SelectedCompileThreadsChoice
    {
        get => CompileThreadOptions.FirstOrDefault(c => c.Value == SelectedCompileThreads);
        set => SelectedCompileThreads = value?.Value ?? SelectedCompileThreads;
    }

    [ObservableProperty]
    private ShaderWaveWidth _selectedWaveWidth;

    [ObservableProperty]
    private ShaderCompileThreads _selectedCompileThreads;

    /// <summary>Empty means the runtime's default (stored as <c>default</c>).</summary>
    [ObservableProperty]
    private string _amdLeaveOut = string.Empty;

    [ObservableProperty]
    private string _leaveOutHashesText = string.Empty;

    [ObservableProperty]
    private bool _noMods;

    /// <summary>Wave width, compile threads and AMD exclusions go to the larp-amd lineage only; LarpCity ignores them.</summary>
    [ObservableProperty]
    private bool _showShaderOptions = true;

    [ObservableProperty]
    private int _changedOverrideCount;

    [ObservableProperty]
    private string _overridesSummary = string.Empty;

    [ObservableProperty]
    private string _lastAdviceText = string.Empty;

    [ObservableProperty]
    private bool _hasLastAdvice;

    [ObservableProperty]
    private bool _canExportFromAdvice;

    [ObservableProperty]
    private bool _canUseWave32FromAdvice;

    [ObservableProperty]
    private bool _canOpenUpdatesFromAdvice;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportSanitizedLogsCommand))]
    private bool _isExporting;

    [ObservableProperty]
    private string _exportedBundlePath = string.Empty;

    [ObservableProperty]
    private string _exportError = string.Empty;

    public bool HasOverrides => ChangedOverrideCount > 0;

    public bool HasExportedBundle => ExportedBundlePath.Length > 0;

    public bool HasExportError => ExportError.Length > 0;

    public string ExportedBundleName => Path.GetFileName(ExportedBundlePath);

    partial void OnSelectedWaveWidthChanged(ShaderWaveWidth value)
    {
        OnPropertyChanged(nameof(SelectedWaveWidthChoice));
        PushToState();
    }

    partial void OnSelectedCompileThreadsChanged(ShaderCompileThreads value)
    {
        OnPropertyChanged(nameof(SelectedCompileThreadsChoice));
        PushToState();
    }

    partial void OnAmdLeaveOutChanged(string value) => PushToState();
    partial void OnLeaveOutHashesTextChanged(string value) => PushToState();
    partial void OnNoModsChanged(bool value) => PushToState();
    partial void OnChangedOverrideCountChanged(int value) => OnPropertyChanged(nameof(HasOverrides));

    partial void OnExportedBundlePathChanged(string value)
    {
        OnPropertyChanged(nameof(HasExportedBundle));
        OnPropertyChanged(nameof(ExportedBundleName));
    }

    partial void OnExportErrorChanged(string value) => OnPropertyChanged(nameof(HasExportError));

    [RelayCommand]
    public void ResetDefaults()
    {
        _state.UpdateProfile(_state.Profile with
        {
            WaveWidth = ShaderWaveWidth.Default,
            CompileThreads = ShaderCompileThreads.Max,
            AmdLeaveOut = AmdLeaveOutDefault,
            LeaveOutHashes = [],
            AmdGlassPrepass = false,
            NoLiveQuads = false,
            PipelineHold = false,
            NoMods = false
        });
    }

    private bool CanExport() => !IsExporting;

    [RelayCommand(CanExecute = nameof(CanExport))]
    public async Task ExportSanitizedLogsAsync(CancellationToken cancellationToken = default)
    {
        IsExporting = true;
        ExportError = string.Empty;
        try
        {
            Result<string> result = await _logBundler
                .CreateSanitizedBundleAsync(_paths.LogsDirectory, cancellationToken)
                .ConfigureAwait(true);

            if (result.IsSuccess)
            {
                ExportedBundlePath = result.Value;
            }
            else
            {
                ExportedBundlePath = string.Empty;
                ExportError = result.Error?.Message ?? _localization.Translate("diagnostics.export_failed");
            }
        }
        finally
        {
            IsExporting = false;
        }
    }

    [RelayCommand]
    public Task OpenBundleFolderAsync(CancellationToken cancellationToken = default) =>
        HasExportedBundle ? _shell.RevealPathAsync(ExportedBundlePath, cancellationToken) : Task.CompletedTask;

    /// <summary>The advice's fix for older larp-amd shader compiler crashes.</summary>
    [RelayCommand]
    public void UseWave32() => SelectedWaveWidth = ShaderWaveWidth.Lanes32;

    [RelayCommand]
    public void OpenUpdates() => NavigateRequested?.Invoke(this, LauncherSection.Updates);

    [RelayCommand]
    public void DismissAdvice() => _state.UpdateLastCrashAdvice(null);

    private void SyncFromState()
    {
        _isSyncing = true;
        try
        {
            if (_optionsLocale != _localization.CurrentLocaleCode)
            {
                _optionsLocale = _localization.CurrentLocaleCode;
                WaveWidthOptions = OptionChoices.ForEnum(_localization, "wave_width", Enum.GetValues<ShaderWaveWidth>());
                CompileThreadOptions = OptionChoices.ForEnum(_localization, "compile_threads", Enum.GetValues<ShaderCompileThreads>());
            }

            ActiveRuntime = RuntimeBadge.ForActive(_localization, _state);
            ShowShaderOptions = _state.ResolveActiveRuntime()?.Adapter.Family != RuntimeAdapterFamily.LarpCity;

            LaunchProfile p = _state.Profile;
            SelectedWaveWidth = p.WaveWidth;
            SelectedCompileThreads = p.CompileThreads;
            OnPropertyChanged(nameof(SelectedWaveWidthChoice));
            OnPropertyChanged(nameof(SelectedCompileThreadsChoice));
            bool amdDefault = string.IsNullOrWhiteSpace(p.AmdLeaveOut) || p.AmdLeaveOut.Equals(AmdLeaveOutDefault, StringComparison.OrdinalIgnoreCase);
            if (amdDefault ? AmdLeaveOut.Trim().Length > 0 : !string.Equals(AmdLeaveOut.Trim(), p.AmdLeaveOut, StringComparison.Ordinal))
            {
                AmdLeaveOut = amdDefault ? string.Empty : p.AmdLeaveOut;
            }

            if (!ParseHashes(LeaveOutHashesText).SequenceEqual(p.LeaveOutHashes, StringComparer.Ordinal))
            {
                LeaveOutHashesText = string.Join(", ", p.LeaveOutHashes);
            }

            NoMods = p.NoMods;

            int changed = (p.NoMods ? 1 : 0) + (p.LeaveOutHashes.Count > 0 ? 1 : 0);
            if (ShowShaderOptions)
            {
                changed += (p.WaveWidth != ShaderWaveWidth.Default ? 1 : 0)
                    + (p.CompileThreads != ShaderCompileThreads.Max ? 1 : 0)
                    + (amdDefault ? 0 : 1);
            }

            ChangedOverrideCount = changed;
            OverridesSummary = changed == 0
                ? _localization.Translate("diagnostics.overrides_all_default")
                : _localization.Translate("diagnostics.overrides_changed", new Dictionary<string, string> { ["count"] = changed.ToString(System.Globalization.CultureInfo.InvariantCulture) });

            CrashAdvice? advice = _state.LastCrashAdvice;
            HasLastAdvice = advice is not null;
            LastAdviceText = advice is not null
                ? _localization.Translate(advice.LocalizationKey, advice.Parameters)
                : string.Empty;
            RecommendedFixAction action = advice?.RecommendedAction ?? RecommendedFixAction.None;
            CanExportFromAdvice = action == RecommendedFixAction.BundleSanitizedLogs;
            CanUseWave32FromAdvice = action == RecommendedFixAction.UpdateLarpOrSetWaveLanes32 && ShowShaderOptions && p.WaveWidth != ShaderWaveWidth.Lanes32;
            CanOpenUpdatesFromAdvice = action is RecommendedFixAction.UpdateLarpOrSetWaveLanes32 or RecommendedFixAction.UpdateRuntime;
        }
        finally
        {
            _isSyncing = false;
        }
    }

    private static string[] ParseHashes(string text) =>
        text.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private void PushToState()
    {
        if (_isSyncing)
        {
            return;
        }

        _state.UpdateProfile(_state.Profile with
        {
            WaveWidth = SelectedWaveWidth,
            CompileThreads = SelectedCompileThreads,
            AmdLeaveOut = string.IsNullOrWhiteSpace(AmdLeaveOut) ? AmdLeaveOutDefault : AmdLeaveOut.Trim(),
            LeaveOutHashes = ParseHashes(LeaveOutHashesText),
            NoMods = NoMods
        });
    }
}
