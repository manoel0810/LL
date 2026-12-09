using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LL.App.Services;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Diagnostics;
using LL.Core.Localization;
using LL.Infrastructure.System;

namespace LL.App.ViewModels;

/// <summary>
/// ViewModel for crash guidance, expert shader/mod overrides, and sanitized log zip generation.
/// </summary>
public sealed partial class DiagnosticsViewModel : ViewModelBase
{
    private readonly LauncherStateStore _state;
    private readonly ILogBundler _logBundler;
    private readonly ILocalizationService _localization;
    private string? _optionsLocale;
    private readonly WorkspacePaths _paths;
    private bool _isSyncing;

    public DiagnosticsViewModel(
        LauncherStateStore state,
        ILogBundler logBundler,
        ILocalizationService localization,
        WorkspacePaths paths)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(logBundler);
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(paths);

        _state = state;
        _logBundler = logBundler;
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

    [ObservableProperty]
    private string _amdLeaveOut = "default";

    [ObservableProperty]
    private string _leaveOutHashesText = string.Empty;

    [ObservableProperty]
    private bool _noMods;

    [ObservableProperty]
    private string _lastAdviceText = string.Empty;

    [ObservableProperty]
    private bool _hasLastAdvice;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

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

    [RelayCommand]
    public void ResetDefaults()
    {
        _state.UpdateProfile(_state.Profile with
        {
            WaveWidth = ShaderWaveWidth.Default,
            CompileThreads = ShaderCompileThreads.Max,
            AmdLeaveOut = "default",
            LeaveOutHashes = [],
            AmdGlassPrepass = false,
            NoLiveQuads = false,
            PipelineHold = false,
            NoMods = false
        });
    }

    [RelayCommand]
    public async Task ExportSanitizedLogsAsync(CancellationToken cancellationToken = default)
    {
        Result<string> result = await _logBundler
            .CreateSanitizedBundleAsync(_paths.LogsDirectory, cancellationToken)
            .ConfigureAwait(false);

        StatusMessage = result.IsSuccess
            ? _localization.Translate(
                "diagnostics.export_logs_ok",
                new Dictionary<string, string> { ["path"] = result.Value })
            : result.Error?.Message ?? string.Empty;
    }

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

            LaunchProfile p = _state.Profile;
            SelectedWaveWidth = p.WaveWidth;
            SelectedCompileThreads = p.CompileThreads;
            OnPropertyChanged(nameof(SelectedWaveWidthChoice));
            OnPropertyChanged(nameof(SelectedCompileThreadsChoice));
            AmdLeaveOut = p.AmdLeaveOut;
            LeaveOutHashesText = string.Join(", ", p.LeaveOutHashes);
            NoMods = p.NoMods;

            CrashAdvice? advice = _state.LastCrashAdvice;
            HasLastAdvice = advice is not null;
            LastAdviceText = advice is not null
                ? _localization.Translate(advice.LocalizationKey, advice.Parameters)
                : string.Empty;
        }
        finally
        {
            _isSyncing = false;
        }
    }

    private void PushToState()
    {
        if (_isSyncing)
        {
            return;
        }

        string[] hashes = LeaveOutHashesText
            .Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        _state.UpdateProfile(_state.Profile with
        {
            WaveWidth = SelectedWaveWidth,
            CompileThreads = SelectedCompileThreads,
            AmdLeaveOut = string.IsNullOrWhiteSpace(AmdLeaveOut) ? "default" : AmdLeaveOut.Trim(),
            LeaveOutHashes = hashes,
            NoMods = NoMods
        });
    }
}
