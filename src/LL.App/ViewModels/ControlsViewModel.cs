using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using LL.App.Services;
using LL.Core.Configuration;
using LL.Core.Localization;
using LL.Core.Runtimes;

namespace LL.App.ViewModels;

/// <summary>
/// Mouse, keyboard, prompt and DualSense options of the active runtime. DualSense touchpad, haptics and trigger
/// strength appear only when the runtime's manifest declares them; its controls <c>extraOptions</c> are listed below.
/// </summary>
public sealed partial class ControlsViewModel : ViewModelBase
{
    private static readonly string[] TriggerStrengths = ["strong", "medium", "weak", "off"];

    private readonly LauncherStateStore _state;
    private readonly ILocalizationService _localization;
    private bool _isSyncing;
    private string? _optionsLocale;
    private string? _extraSignature;

    public ControlsViewModel(LauncherStateStore state, ILocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(localization);
        _state = state;
        _localization = localization;

        _state.StateChanged += (_, _) => SyncFromState();
        _localization.CurrentLocaleChanged += (_, _) =>
        {
            _optionsLocale = null;
            SyncFromState();
        };
        SyncFromState();
    }

    public ObservableCollection<ExtraOptionItem> ExtraControlsOptions { get; } = [];

    [ObservableProperty]
    private RuntimeBadge _activeRuntime = new(RuntimeIds.LarpAmd, RuntimeIds.LarpAmd, null);

    [ObservableProperty]
    private IReadOnlyList<OptionChoice<InputControlMode>> _inputModeOptions = [];

    [ObservableProperty]
    private IReadOnlyList<OptionChoice<ButtonPromptStyle>> _promptStyleOptions = [];

    [ObservableProperty]
    private IReadOnlyList<OptionChoice<string>> _triggerStrengthOptions = [];

    [ObservableProperty]
    private InputControlMode _selectedInputMode;

    [ObservableProperty]
    private ButtonPromptStyle _selectedPromptStyle;

    [ObservableProperty]
    private double _mouseSensitivity = 1.0;

    [ObservableProperty]
    private bool _mouseInvertY;

    [ObservableProperty]
    private bool _wheelScrollInvert;

    [ObservableProperty]
    private bool _vehicleAutoCenter = true;

    [ObservableProperty]
    private bool _dualSenseTriggers = true;

    [ObservableProperty]
    private bool _dualSenseTriggerRumble;

    [ObservableProperty]
    private string _dualSenseLightbar = "off";

    [ObservableProperty]
    private bool _dualSenseTouchpad = true;

    [ObservableProperty]
    private bool _dualSenseHaptics = true;

    [ObservableProperty]
    private string _dualSenseTriggerStrength = "strong";

    [ObservableProperty]
    private bool _showDualSenseTouchpad;

    [ObservableProperty]
    private bool _showDualSenseHaptics;

    public bool HasExtraControlsOptions => ExtraControlsOptions.Count > 0;

    public OptionChoice<InputControlMode>? SelectedInputModeChoice
    {
        get => InputModeOptions.FirstOrDefault(c => c.Value == SelectedInputMode);
        set => SelectedInputMode = value?.Value ?? SelectedInputMode;
    }

    public OptionChoice<ButtonPromptStyle>? SelectedPromptStyleChoice
    {
        get => PromptStyleOptions.FirstOrDefault(c => c.Value == SelectedPromptStyle);
        set => SelectedPromptStyle = value?.Value ?? SelectedPromptStyle;
    }

    public OptionChoice<string>? SelectedTriggerStrengthChoice
    {
        get => TriggerStrengthOptions.FirstOrDefault(c => string.Equals(c.Value, DualSenseTriggerStrength, StringComparison.OrdinalIgnoreCase));
        set => DualSenseTriggerStrength = value?.Value ?? DualSenseTriggerStrength;
    }

    partial void OnSelectedInputModeChanged(InputControlMode value)
    {
        OnPropertyChanged(nameof(SelectedInputModeChoice));
        PushToState();
    }

    partial void OnSelectedPromptStyleChanged(ButtonPromptStyle value)
    {
        OnPropertyChanged(nameof(SelectedPromptStyleChoice));
        PushToState();
    }

    partial void OnDualSenseTriggerStrengthChanged(string value)
    {
        OnPropertyChanged(nameof(SelectedTriggerStrengthChoice));
        PushToState();
    }

    partial void OnMouseSensitivityChanged(double value) => PushToState();
    partial void OnMouseInvertYChanged(bool value) => PushToState();
    partial void OnWheelScrollInvertChanged(bool value) => PushToState();
    partial void OnVehicleAutoCenterChanged(bool value) => PushToState();
    partial void OnDualSenseTriggersChanged(bool value) => PushToState();
    partial void OnDualSenseTriggerRumbleChanged(bool value) => PushToState();
    partial void OnDualSenseLightbarChanged(string value) => PushToState();
    partial void OnDualSenseTouchpadChanged(bool value) => PushToState();
    partial void OnDualSenseHapticsChanged(bool value) => PushToState();

    private void SyncFromState()
    {
        _isSyncing = true;
        try
        {
            RuntimeManifest? runtime = _state.ResolveActiveRuntime()?.Manifest;
            RuntimeCapabilities caps = runtime?.Capabilities ?? RuntimeCapabilities.None;
            ActiveRuntime = RuntimeBadge.ForActive(_localization, _state);
            ShowDualSenseTouchpad = caps.SupportsDualSenseTouchpad;
            ShowDualSenseHaptics = caps.SupportsDualSenseHaptics;

            if (_optionsLocale != _localization.CurrentLocaleCode)
            {
                _optionsLocale = _localization.CurrentLocaleCode;
                InputModeOptions = OptionChoices.ForEnum(_localization, "input_mode", Enum.GetValues<InputControlMode>());
                PromptStyleOptions = OptionChoices.ForEnum(_localization, "prompt_style", Enum.GetValues<ButtonPromptStyle>());
                TriggerStrengthOptions = [.. TriggerStrengths.Select(s => new OptionChoice<string>(s, _localization.Translate($"enum.trigger_strength.{s}")))];
            }

            LaunchProfile p = _state.Profile;
            SelectedInputMode = p.InputMode;
            SelectedPromptStyle = p.Prompts;
            MouseSensitivity = p.MouseSensitivity;
            MouseInvertY = p.MouseInvertY;
            WheelScrollInvert = p.WheelScrollInvert;
            VehicleAutoCenter = p.VehicleAutoCenter;
            DualSenseTriggers = p.DualSenseTriggers;
            DualSenseTriggerRumble = p.DualSenseTriggerRumble;
            DualSenseLightbar = p.DualSenseLightbar;
            DualSenseTouchpad = p.DualSenseTouchpad;
            DualSenseHaptics = p.DualSenseHaptics;
            DualSenseTriggerStrength = string.IsNullOrWhiteSpace(p.DualSenseTriggerStrength) ? "strong" : p.DualSenseTriggerStrength.Trim().ToLowerInvariant();
            OnPropertyChanged(nameof(SelectedInputModeChoice));
            OnPropertyChanged(nameof(SelectedPromptStyleChoice));
            OnPropertyChanged(nameof(SelectedTriggerStrengthChoice));

            ExtraOptionItem.Sync(ExtraControlsOptions, ref _extraSignature, runtime, RuntimeOptionSection.Controls, _state, _localization);
            OnPropertyChanged(nameof(HasExtraControlsOptions));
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

        _state.UpdateProfile(_state.Profile with
        {
            InputMode = SelectedInputMode,
            Prompts = SelectedPromptStyle,
            MouseSensitivity = MouseSensitivity,
            MouseInvertY = MouseInvertY,
            WheelScrollInvert = WheelScrollInvert,
            VehicleAutoCenter = VehicleAutoCenter,
            DualSenseTriggers = DualSenseTriggers,
            DualSenseTriggerRumble = DualSenseTriggerRumble,
            DualSenseLightbar = string.IsNullOrWhiteSpace(DualSenseLightbar) ? "off" : DualSenseLightbar.Trim(),
            DualSenseTouchpad = DualSenseTouchpad,
            DualSenseHaptics = DualSenseHaptics,
            DualSenseTriggerStrength = DualSenseTriggerStrength
        });
    }
}
