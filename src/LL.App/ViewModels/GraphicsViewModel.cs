using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LL.App.Services;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Hardware;
using LL.Core.Localization;

namespace LL.App.ViewModels;

/// <summary>
/// ViewModel for Graphics & Smart Console Profile settings.
/// </summary>
public sealed partial class GraphicsViewModel : ViewModelBase
{
    private readonly LauncherStateStore _state;
    private readonly ILocalizationService _localization;
    private bool _isSyncing;

    public GraphicsViewModel(LauncherStateStore state, ILocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(localization);

        _state = state;
        _localization = localization;

        _state.StateChanged += (_, _) => SyncFromState();
        SyncFromState();
    }

    public IReadOnlyList<ConsoleProfile> ConsoleOptions { get; } = Enum.GetValues<ConsoleProfile>();

    public IReadOnlyList<DisplayMode> DisplayModeOptions { get; } = Enum.GetValues<DisplayMode>();

    // DittoSR exists only in LarpCity: it joins the list when the screens follow the active runtime's capabilities (M4).
    public IReadOnlyList<UpscalerMode> UpscalerOptions { get; } = [.. Enum.GetValues<UpscalerMode>().Where(static m => m != UpscalerMode.DittoSr)];

    public IReadOnlyList<FrameGenerationMode> FrameGenerationOptions { get; } = Enum.GetValues<FrameGenerationMode>();

    public IReadOnlyList<FrameGenPacingMode> FrameGenPacingOptions { get; } = Enum.GetValues<FrameGenPacingMode>();

    public IReadOnlyList<LowLatencyMode> LowLatencyOptions { get; } = Enum.GetValues<LowLatencyMode>();

    [ObservableProperty]
    private ConsoleProfile _selectedConsole;

    [ObservableProperty]
    private DisplayMode _selectedDisplayMode;

    [ObservableProperty]
    private UpscalerMode _selectedUpscaler;

    [ObservableProperty]
    private FrameGenerationMode _selectedFrameGeneration;

    [ObservableProperty]
    private FrameGenPacingMode _selectedFrameGenPacing;

    [ObservableProperty]
    private LowLatencyMode _selectedLowLatency;

    [ObservableProperty]
    private string _streamBudgetText = string.Empty;

    [ObservableProperty]
    private bool _hdrEnabled;

    [ObservableProperty]
    private bool _fgHudless = true;

    [ObservableProperty]
    private bool _showNvidiaOptions = true;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    partial void OnSelectedConsoleChanged(ConsoleProfile value) => PushToState();
    partial void OnSelectedDisplayModeChanged(DisplayMode value) => PushToState();
    partial void OnSelectedUpscalerChanged(UpscalerMode value) => PushToState();
    partial void OnSelectedFrameGenerationChanged(FrameGenerationMode value) => PushToState();
    partial void OnSelectedFrameGenPacingChanged(FrameGenPacingMode value) => PushToState();
    partial void OnSelectedLowLatencyChanged(LowLatencyMode value) => PushToState();
    partial void OnStreamBudgetTextChanged(string value) => PushToState();
    partial void OnHdrEnabledChanged(bool value) => PushToState();
    partial void OnFgHudlessChanged(bool value) => PushToState();

    [RelayCommand]
    public async Task SaveOptionsAsync(CancellationToken cancellationToken = default)
    {
        Result result = await _state.SaveOptionsIniAsync(cancellationToken).ConfigureAwait(false);
        StatusMessage = result.IsSuccess
            ? _localization.Translate("graphics.saved_status")
            : result.Error?.Message ?? string.Empty;
    }

    private void SyncFromState()
    {
        _isSyncing = true;
        try
        {
            LaunchProfile p = _state.Profile;
            SelectedConsole = p.Console;
            SelectedDisplayMode = p.DisplayMode;
            SelectedUpscaler = p.Upscaler;
            SelectedFrameGeneration = p.FrameGeneration;
            SelectedFrameGenPacing = p.FrameGenPacing;
            SelectedLowLatency = p.LowLatency;
            StreamBudgetText = p.StreamBudgetMb?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            HdrEnabled = p.HdrEnabled;
            FgHudless = p.FgHudless;

            ShowNvidiaOptions = _state.Hardware is null || _state.Hardware.GpuVendor == GpuVendor.Nvidia;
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

        int? parsedBudget = int.TryParse(StreamBudgetText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int mb) && mb > 0
            ? mb
            : null;

        _state.UpdateProfile(_state.Profile with
        {
            Console = SelectedConsole,
            DisplayMode = SelectedDisplayMode,
            Upscaler = SelectedUpscaler,
            FrameGeneration = SelectedFrameGeneration,
            FrameGenPacing = SelectedFrameGenPacing,
            LowLatency = SelectedLowLatency,
            StreamBudgetMb = parsedBudget,
            HdrEnabled = HdrEnabled,
            FgHudless = FgHudless
        });
    }
}
