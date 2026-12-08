using CommunityToolkit.Mvvm.ComponentModel;
using LL.App.Services;
using LL.Core.Configuration;

namespace LL.App.ViewModels;

/// <summary>
/// ViewModel for Mouse, Keyboard, Prompts, and DualSense controller options.
/// </summary>
public sealed partial class ControlsViewModel : ViewModelBase
{
    private readonly LauncherStateStore _state;
    private bool _isSyncing;

    public ControlsViewModel(LauncherStateStore state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _state = state;

        _state.StateChanged += (_, _) => SyncFromState();
        SyncFromState();
    }

    public IReadOnlyList<InputControlMode> InputModeOptions { get; } = Enum.GetValues<InputControlMode>();

    public IReadOnlyList<ButtonPromptStyle> PromptStyleOptions { get; } = Enum.GetValues<ButtonPromptStyle>();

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

    partial void OnSelectedInputModeChanged(InputControlMode value) => PushToState();
    partial void OnSelectedPromptStyleChanged(ButtonPromptStyle value) => PushToState();
    partial void OnMouseSensitivityChanged(double value) => PushToState();
    partial void OnMouseInvertYChanged(bool value) => PushToState();
    partial void OnWheelScrollInvertChanged(bool value) => PushToState();
    partial void OnVehicleAutoCenterChanged(bool value) => PushToState();
    partial void OnDualSenseTriggersChanged(bool value) => PushToState();
    partial void OnDualSenseTriggerRumbleChanged(bool value) => PushToState();
    partial void OnDualSenseLightbarChanged(string value) => PushToState();

    private void SyncFromState()
    {
        _isSyncing = true;
        try
        {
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
            DualSenseLightbar = string.IsNullOrWhiteSpace(DualSenseLightbar) ? "off" : DualSenseLightbar.Trim()
        });
    }
}
