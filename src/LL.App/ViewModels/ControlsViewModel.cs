using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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
    private const string LightbarDefaultMode = "default";
    private const string LightbarCustomMode = "custom";

    /// <summary>Prefilled when the user first picks a custom colour, so the choice takes effect right away.</summary>
    private const string LightbarStarterColor = "FFFFFF";

    private readonly LauncherStateStore _state;
    private readonly ILocalizationService _localization;
    private bool _isSyncing;
    private string? _optionsLocale;
    private string? _extraSignature;
    private bool? _lightbarFollowsGame;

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

    /// <summary>"Desligada" (larp-amd lineage) or "Segue o jogo" (LarpCity, whose bar follows the title), plus a custom colour.</summary>
    [ObservableProperty]
    private IReadOnlyList<OptionChoice<string>> _lightbarModeOptions = [];

    [ObservableProperty]
    private bool _isLightbarCustom;

    [ObservableProperty]
    private string _lightbarColorText = string.Empty;

    [ObservableProperty]
    private IBrush? _lightbarPreviewBrush;

    [ObservableProperty]
    private bool _isLightbarColorInvalid;

    public bool HasExtraControlsOptions => ExtraControlsOptions.Count > 0;

    public bool IsMouseSensitivityDefault => Math.Abs(MouseSensitivity - 1.0) < 0.001;

    public string MouseSensitivityText => MouseSensitivity.ToString("0.00", LauncherCulture()) + "x";

    /// <summary>Trigger strength and trigger rumble only matter while the adaptive triggers are on.</summary>
    public bool ShowTriggerStrength => ShowDualSenseHaptics && DualSenseTriggers;

    public OptionChoice<string>? SelectedLightbarModeChoice
    {
        get => LightbarModeOptions.FirstOrDefault(c => c.Value == (IsLightbarCustom ? LightbarCustomMode : LightbarDefaultMode));
        set
        {
            if (value is null || (value.Value == LightbarCustomMode) == IsLightbarCustom)
            {
                return;
            }

            IsLightbarCustom = value.Value == LightbarCustomMode;
            if (IsLightbarCustom && NormalizeHex(LightbarColorText) is null)
            {
                LightbarColorText = LightbarStarterColor;
            }

            ApplyLightbar();
            OnPropertyChanged();
        }
    }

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

    partial void OnMouseSensitivityChanged(double value)
    {
        OnPropertyChanged(nameof(IsMouseSensitivityDefault));
        OnPropertyChanged(nameof(MouseSensitivityText));
        PushToState();
    }

    partial void OnDualSenseTriggersChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowTriggerStrength));
        PushToState();
    }

    partial void OnShowDualSenseHapticsChanged(bool value) => OnPropertyChanged(nameof(ShowTriggerStrength));

    partial void OnLightbarColorTextChanged(string value)
    {
        UpdateLightbarPreview();
        if (!_isSyncing)
        {
            ApplyLightbar();
        }
    }

    /// <summary>Numbers follow the launcher's language (1,00x / 1.00x), not the OS culture.</summary>
    private CultureInfo LauncherCulture()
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

    [RelayCommand]
    public void ResetMouseSensitivity() => MouseSensitivity = 1.0;

    /// <summary>Turns <c>RRGGBB</c> or <c>#rrggbb</c> into <c>RRGGBB</c>; anything else is not a colour.</summary>
    public static string? NormalizeHex(string? text)
    {
        string trimmed = (text ?? string.Empty).Trim().TrimStart('#');
        return trimmed.Length == 6 && trimmed.All(Uri.IsHexDigit) ? trimmed.ToUpperInvariant() : null;
    }

    private void ApplyLightbar()
    {
        if (!IsLightbarCustom)
        {
            DualSenseLightbar = _lightbarFollowsGame == true ? "auto" : "off";
        }
        else if (NormalizeHex(LightbarColorText) is { } hex)
        {
            DualSenseLightbar = hex; // an unfinished colour keeps the last valid one
        }

        UpdateLightbarPreview();
    }

    private void UpdateLightbarPreview()
    {
        string? hex = NormalizeHex(LightbarColorText);
        LightbarPreviewBrush = hex is null
            ? null
            : new SolidColorBrush(Color.FromRgb(
                byte.Parse(hex.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                byte.Parse(hex.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                byte.Parse(hex.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
        IsLightbarColorInvalid = IsLightbarCustom && hex is null;
    }
    partial void OnMouseInvertYChanged(bool value) => PushToState();
    partial void OnWheelScrollInvertChanged(bool value) => PushToState();
    partial void OnVehicleAutoCenterChanged(bool value) => PushToState();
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
            bool followsGame = _state.ResolveActiveRuntime()?.Adapter.Family == RuntimeAdapterFamily.LarpCity;

            if (_optionsLocale != _localization.CurrentLocaleCode)
            {
                _optionsLocale = _localization.CurrentLocaleCode;
                InputModeOptions = OptionChoices.ForEnum(_localization, "input_mode", Enum.GetValues<InputControlMode>());
                PromptStyleOptions = OptionChoices.ForEnum(_localization, "prompt_style", Enum.GetValues<ButtonPromptStyle>());
                TriggerStrengthOptions = [.. TriggerStrengths.Select(s => new OptionChoice<string>(s, _localization.Translate($"enum.trigger_strength.{s}")))];
                _lightbarFollowsGame = null;
                OnPropertyChanged(nameof(MouseSensitivityText));
            }

            if (_lightbarFollowsGame != followsGame)
            {
                _lightbarFollowsGame = followsGame;
                LightbarModeOptions =
                [
                    new OptionChoice<string>(LightbarDefaultMode, _localization.Translate(followsGame ? "controls.lightbar_follow_game" : "controls.lightbar_off")),
                    new OptionChoice<string>(LightbarCustomMode, _localization.Translate("controls.lightbar_custom"))
                ];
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
            string? storedColor = NormalizeHex(p.DualSenseLightbar);
            IsLightbarCustom = storedColor is not null;
            if (storedColor is not null && NormalizeHex(LightbarColorText) != storedColor)
            {
                LightbarColorText = storedColor;
            }

            UpdateLightbarPreview();
            DualSenseTouchpad = p.DualSenseTouchpad;
            DualSenseHaptics = p.DualSenseHaptics;
            DualSenseTriggerStrength = string.IsNullOrWhiteSpace(p.DualSenseTriggerStrength) ? "strong" : p.DualSenseTriggerStrength.Trim().ToLowerInvariant();
            OnPropertyChanged(nameof(SelectedInputModeChoice));
            OnPropertyChanged(nameof(SelectedPromptStyleChoice));
            OnPropertyChanged(nameof(SelectedTriggerStrengthChoice));
            OnPropertyChanged(nameof(SelectedLightbarModeChoice));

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
