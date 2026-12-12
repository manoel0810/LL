using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LL.App.Services;
using LL.Core.Configuration;
using LL.Core.Hardware;
using LL.Core.Localization;
using LL.Core.Runtimes;

namespace LL.App.ViewModels;

/// <summary>
/// Graphics and console profile settings of the active runtime. Runtime-only settings (DittoSR, frame generation
/// multiplier, Reflex modes, card budget, resolution and scale, language) appear only when the runtime's manifest
/// declares them, and the manifest's own <c>extraOptions</c> are listed below.
/// </summary>
public sealed partial class GraphicsViewModel : ViewModelBase
{
    private static readonly string[] UpscalerScales = ["native", "ultra quality", "quality", "balanced", "performance", "ultra performance"];

    private readonly LauncherStateStore _state;
    private readonly ILocalizationService _localization;
    private bool _isSyncing;
    private string? _optionsSignature;
    private string? _extraGraphicsSignature;
    private string? _extraAdvancedSignature;

    public GraphicsViewModel(LauncherStateStore state, ILocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(localization);

        _state = state;
        _localization = localization;

        _state.StateChanged += (_, _) => SyncFromState();
        _localization.CurrentLocaleChanged += (_, _) =>
        {
            _optionsSignature = null;
            SyncFromState();
        };
        SyncFromState();
    }

    public ObservableCollection<ExtraOptionItem> ExtraGraphicsOptions { get; } = [];

    public ObservableCollection<ExtraOptionItem> ExtraAdvancedOptions { get; } = [];

    [ObservableProperty]
    private RuntimeBadge _activeRuntime = new(RuntimeIds.LarpAmd, RuntimeIds.LarpAmd, null);

    [ObservableProperty]
    private IReadOnlyList<OptionChoice<ConsoleProfile>> _consoleOptions = [];

    [ObservableProperty]
    private IReadOnlyList<OptionChoice<DisplayMode>> _displayModeOptions = [];

    [ObservableProperty]
    private IReadOnlyList<OptionChoice<UpscalerMode>> _upscalerOptions = [];

    [ObservableProperty]
    private IReadOnlyList<OptionChoice<FrameGenerationMode>> _frameGenerationOptions = [];

    [ObservableProperty]
    private IReadOnlyList<OptionChoice<FrameGenPacingMode>> _frameGenPacingOptions = [];

    [ObservableProperty]
    private IReadOnlyList<OptionChoice<LowLatencyMode>> _lowLatencyOptions = [];

    [ObservableProperty]
    private IReadOnlyList<OptionChoice<ReflexMode?>> _reflexOptions = [];

    [ObservableProperty]
    private IReadOnlyList<OptionChoice<int?>> _frameGenMultiplierOptions = [];

    [ObservableProperty]
    private IReadOnlyList<OptionChoice<string>> _upscalerScaleOptions = [];

    [ObservableProperty]
    private IReadOnlyList<OptionChoice<string>> _runtimeLanguageOptions = [];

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
    private ReflexMode? _selectedReflex;

    [ObservableProperty]
    private int? _selectedFrameGenMultiplier;

    [ObservableProperty]
    private string _selectedUpscalerScale = string.Empty;

    [ObservableProperty]
    private string _selectedRuntimeLanguage = string.Empty;

    [ObservableProperty]
    private string _streamBudgetText = string.Empty;

    [ObservableProperty]
    private string _cardBudgetText = string.Empty;

    [ObservableProperty]
    private string _resolutionText = string.Empty;

    [ObservableProperty]
    private bool _hdrEnabled;

    [ObservableProperty]
    private bool _fgHudless = true;

    [ObservableProperty]
    private bool _showNvidiaOptions = true;

    [ObservableProperty]
    private bool _showReflex;

    /// <summary>Anti-Lag 2 (<c>LARP_ANTILAG2</c>): hidden on a runtime that does not read it.</summary>
    [ObservableProperty]
    private bool _showLowLatency = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFgHudlessRow))]
    private bool _showFgHudless = true;

    [ObservableProperty]
    private bool _showFrameGenMultiplier;

    [ObservableProperty]
    private bool _showCardBudget;

    [ObservableProperty]
    private bool _showResolutionAndScale;

    [ObservableProperty]
    private bool _showRuntimeLanguage;

    /// <summary>Hardware and the active runtime are known, so a recommended profile exists.</summary>
    [ObservableProperty]
    private bool _hasRecommendation;

    [ObservableProperty]
    private bool _isRecommendedApplied;

    [ObservableProperty]
    private string _recommendedSummary = string.Empty;

    [ObservableProperty]
    private bool _isAdvancedExpanded;

    public bool HasRuntimeSection => ShowReflex || ShowFrameGenMultiplier || ShowCardBudget || ShowResolutionAndScale || ShowRuntimeLanguage;

    public bool IsFrameGenerationOn => SelectedFrameGeneration != FrameGenerationMode.Off;

    public bool ShowFrameGenMultiplierRow => ShowFrameGenMultiplier && IsFrameGenerationOn;

    public bool ShowFgHudlessRow => ShowFgHudless && IsFrameGenerationOn;

    public bool ShowUpscalerScaleRow => ShowResolutionAndScale && SelectedUpscaler != UpscalerMode.Off;

    public bool HasExtraGraphicsOptions => ExtraGraphicsOptions.Count > 0;

    public bool HasExtraAdvancedOptions => ExtraAdvancedOptions.Count > 0;

    // Combo boxes bind to the translated choice; the profile keeps the plain value.
    public OptionChoice<ConsoleProfile>? SelectedConsoleChoice
    {
        get => ConsoleOptions.FirstOrDefault(c => c.Value == SelectedConsole);
        set => SelectedConsole = value?.Value ?? SelectedConsole;
    }

    public OptionChoice<DisplayMode>? SelectedDisplayModeChoice
    {
        get => DisplayModeOptions.FirstOrDefault(c => c.Value == SelectedDisplayMode);
        set => SelectedDisplayMode = value?.Value ?? SelectedDisplayMode;
    }

    public OptionChoice<UpscalerMode>? SelectedUpscalerChoice
    {
        get => UpscalerOptions.FirstOrDefault(c => c.Value == SelectedUpscaler);
        set => SelectedUpscaler = value?.Value ?? SelectedUpscaler;
    }

    public OptionChoice<FrameGenerationMode>? SelectedFrameGenerationChoice
    {
        get => FrameGenerationOptions.FirstOrDefault(c => c.Value == SelectedFrameGeneration);
        set => SelectedFrameGeneration = value?.Value ?? SelectedFrameGeneration;
    }

    public OptionChoice<FrameGenPacingMode>? SelectedFrameGenPacingChoice
    {
        get => FrameGenPacingOptions.FirstOrDefault(c => c.Value == SelectedFrameGenPacing);
        set => SelectedFrameGenPacing = value?.Value ?? SelectedFrameGenPacing;
    }

    public OptionChoice<LowLatencyMode>? SelectedLowLatencyChoice
    {
        get => LowLatencyOptions.FirstOrDefault(c => c.Value == SelectedLowLatency);
        set => SelectedLowLatency = value?.Value ?? SelectedLowLatency;
    }

    public OptionChoice<ReflexMode?>? SelectedReflexChoice
    {
        get => ReflexOptions.FirstOrDefault(c => c.Value == SelectedReflex);
        set
        {
            if (value is not null)
            {
                SelectedReflex = value.Value;
            }
        }
    }

    public OptionChoice<int?>? SelectedFrameGenMultiplierChoice
    {
        get => FrameGenMultiplierOptions.FirstOrDefault(c => c.Value == SelectedFrameGenMultiplier);
        set
        {
            if (value is not null)
            {
                SelectedFrameGenMultiplier = value.Value;
            }
        }
    }

    public OptionChoice<string>? SelectedUpscalerScaleChoice
    {
        get => UpscalerScaleOptions.FirstOrDefault(c => string.Equals(c.Value, SelectedUpscalerScale, StringComparison.OrdinalIgnoreCase));
        set => SelectedUpscalerScale = value?.Value ?? SelectedUpscalerScale;
    }

    public OptionChoice<string>? SelectedRuntimeLanguageChoice
    {
        get => RuntimeLanguageOptions.FirstOrDefault(c => string.Equals(c.Value, SelectedRuntimeLanguage, StringComparison.OrdinalIgnoreCase));
        set => SelectedRuntimeLanguage = value?.Value ?? SelectedRuntimeLanguage;
    }

    partial void OnSelectedConsoleChanged(ConsoleProfile value) => Changed(nameof(SelectedConsoleChoice));
    partial void OnSelectedDisplayModeChanged(DisplayMode value) => Changed(nameof(SelectedDisplayModeChoice));
    partial void OnSelectedUpscalerChanged(UpscalerMode value)
    {
        OnPropertyChanged(nameof(ShowUpscalerScaleRow));
        Changed(nameof(SelectedUpscalerChoice));
    }

    partial void OnSelectedFrameGenerationChanged(FrameGenerationMode value)
    {
        OnPropertyChanged(nameof(IsFrameGenerationOn));
        OnPropertyChanged(nameof(ShowFrameGenMultiplierRow));
        OnPropertyChanged(nameof(ShowFgHudlessRow));
        Changed(nameof(SelectedFrameGenerationChoice));
    }
    partial void OnSelectedFrameGenPacingChanged(FrameGenPacingMode value) => Changed(nameof(SelectedFrameGenPacingChoice));
    partial void OnSelectedLowLatencyChanged(LowLatencyMode value) => Changed(nameof(SelectedLowLatencyChoice));
    partial void OnSelectedReflexChanged(ReflexMode? value) => Changed(nameof(SelectedReflexChoice));
    partial void OnSelectedFrameGenMultiplierChanged(int? value) => Changed(nameof(SelectedFrameGenMultiplierChoice));
    partial void OnSelectedUpscalerScaleChanged(string value) => Changed(nameof(SelectedUpscalerScaleChoice));
    partial void OnSelectedRuntimeLanguageChanged(string value) => Changed(nameof(SelectedRuntimeLanguageChoice));
    partial void OnStreamBudgetTextChanged(string value) => PushToState();
    partial void OnCardBudgetTextChanged(string value) => PushToState();
    partial void OnResolutionTextChanged(string value) => PushToState();
    partial void OnHdrEnabledChanged(bool value) => PushToState();
    partial void OnFgHudlessChanged(bool value) => PushToState();

    /// <summary>Applies the active runtime's recommended profile for this PC (the same one Play offers).</summary>
    [RelayCommand]
    public void ApplyRecommended()
    {
        if (RecommendedProfile() is { } recommended)
        {
            _state.UpdateProfile(recommended);
        }
    }

    [RelayCommand]
    public void ToggleAdvancedExpanded() => IsAdvancedExpanded = !IsAdvancedExpanded;

    private LaunchProfile? RecommendedProfile() =>
        _state.Hardware is { } hardware && _state.ResolveActiveRuntime() is { } runtime
            ? runtime.Adapter.RecommendProfile(runtime.Manifest, hardware, _state.Profile)
            : null;

    private void RefreshRecommendation()
    {
        LaunchProfile? recommended = RecommendedProfile();
        HasRecommendation = recommended is not null;
        IsRecommendedApplied = recommended is not null && recommended == _state.Profile;
        RecommendedSummary = recommended is not null && _state.Hardware is { } hardware
            ? _localization.Translate(
                "play.recommended_summary",
                new Dictionary<string, string>
                {
                    ["console"] = recommended.Console == ConsoleProfile.SeriesS ? "Xbox Series S" : "Xbox Series X",
                    ["vramGb"] = hardware.VramGb.ToString("0.#", CultureInfo.InvariantCulture)
                })
            : string.Empty;
    }

    private void Changed(string choiceProperty)
    {
        OnPropertyChanged(choiceProperty);
        PushToState();
    }

    private void SyncFromState()
    {
        _isSyncing = true;
        try
        {
            RuntimeManifest? runtime = _state.ResolveActiveRuntime()?.Manifest;
            RuntimeCapabilities caps = runtime?.Capabilities ?? RuntimeCapabilities.None;
            ActiveRuntime = RuntimeBadge.ForActive(_localization, _state);

            ShowNvidiaOptions = _state.Hardware is null || _state.Hardware.GpuVendor == GpuVendor.Nvidia;
            // Reflex is NVIDIA-only: an AMD or Intel card never sees it, even when the runtime supports it.
            ShowReflex = caps.SupportsReflexModes && ShowNvidiaOptions;
            ShowFrameGenMultiplier = caps.SupportsFrameGenMultiplier;
            ShowLowLatency = runtime?.Reads("LARP_ANTILAG2") ?? true;
            ShowFgHudless = runtime?.Reads("LARP_FG_HUDLESS") ?? true;
            ShowCardBudget = caps.SupportsCardBudgetFlag;
            ShowResolutionAndScale = runtime?.AdapterFamily == RuntimeAdapterFamily.LarpCity;
            ShowRuntimeLanguage = caps.SupportsLangFlag;
            OnPropertyChanged(nameof(HasRuntimeSection));
            OnPropertyChanged(nameof(ShowFrameGenMultiplierRow));
            OnPropertyChanged(nameof(ShowUpscalerScaleRow));

            RebuildOptions(caps);

            LaunchProfile p = _state.Profile;
            SelectedConsole = p.Console;
            SelectedDisplayMode = p.DisplayMode;
            SelectedUpscaler = p.Upscaler;
            SelectedFrameGeneration = p.FrameGeneration;
            SelectedFrameGenPacing = p.FrameGenPacing;
            SelectedLowLatency = p.LowLatency;
            SelectedReflex = p.Reflex;
            SelectedFrameGenMultiplier = p.FrameGenMultiplier;
            SelectedUpscalerScale = p.UpscalerScale?.Trim().ToLowerInvariant() ?? string.Empty;
            SelectedRuntimeLanguage = p.RuntimeLanguage?.Trim() ?? string.Empty;
            SetTextIfDifferent(p.StreamBudgetMb, StreamBudgetText, v => StreamBudgetText = v);
            SetTextIfDifferent(p.CardBudgetMb, CardBudgetText, v => CardBudgetText = v);
            if (!string.Equals(ResolutionText.Trim(), p.Resolution ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            {
                ResolutionText = p.Resolution ?? string.Empty;
            }

            HdrEnabled = p.HdrEnabled;
            FgHudless = p.FgHudless;
            RaiseChoices();

            ExtraOptionItem.Sync(ExtraGraphicsOptions, ref _extraGraphicsSignature, runtime, RuntimeOptionSection.Graphics, _state, _localization);
            ExtraOptionItem.Sync(ExtraAdvancedOptions, ref _extraAdvancedSignature, runtime, RuntimeOptionSection.Advanced, _state, _localization);
            OnPropertyChanged(nameof(HasExtraGraphicsOptions));
            OnPropertyChanged(nameof(HasExtraAdvancedOptions));
            RefreshRecommendation();
        }
        finally
        {
            _isSyncing = false;
        }
    }

    /// <summary>A text field keeps what the user typed while it still parses to the stored number.</summary>
    private static void SetTextIfDifferent(int? stored, string current, Action<string> set)
    {
        int? typed = ParsePositive(current);
        if (typed != stored)
        {
            set(stored?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
        }
    }

    private void RebuildOptions(RuntimeCapabilities caps)
    {
        string signature = $"{_localization.CurrentLocaleCode}|{caps.SupportsDittoSrUpscaler}";
        if (signature == _optionsSignature)
        {
            return;
        }

        _optionsSignature = signature;
        ConsoleOptions = OptionChoices.ForEnum(_localization, "console", Enum.GetValues<ConsoleProfile>());
        DisplayModeOptions = OptionChoices.ForEnum(_localization, "display_mode", Enum.GetValues<DisplayMode>());
        UpscalerOptions = OptionChoices.ForEnum(
            _localization,
            "upscaler",
            Enum.GetValues<UpscalerMode>().Where(m => m != UpscalerMode.DittoSr || caps.SupportsDittoSrUpscaler));
        FrameGenerationOptions = OptionChoices.ForEnum(_localization, "frame_generation", Enum.GetValues<FrameGenerationMode>());
        FrameGenPacingOptions = OptionChoices.ForEnum(_localization, "frame_gen_pacing", Enum.GetValues<FrameGenPacingMode>());
        LowLatencyOptions = OptionChoices.ForEnum(_localization, "low_latency", Enum.GetValues<LowLatencyMode>());
        ReflexOptions = OptionChoices.WithDefault(_localization, OptionChoices.ForEnum(_localization, "reflex", Enum.GetValues<ReflexMode>()));
        FrameGenMultiplierOptions =
        [
            new OptionChoice<int?>(null, _localization.Translate("option.runtime_default")),
            .. Enumerable.Range(2, 5).Select(static m => new OptionChoice<int?>(m, string.Create(CultureInfo.InvariantCulture, $"{m}x")))
        ];
        UpscalerScaleOptions =
        [
            new OptionChoice<string>(string.Empty, _localization.Translate("option.runtime_default")),
            .. UpscalerScales.Select(s => new OptionChoice<string>(s, RuntimeText.TranslateOr(_localization, $"enum.upscaler_scale.{s.Replace(' ', '_')}", s)))
        ];
        RuntimeLanguageOptions =
        [
            new OptionChoice<string>(string.Empty, _localization.Translate("option.runtime_default")),
            new OptionChoice<string>(LaunchProfile.FollowLauncherLanguage, _localization.Translate("option.lang_launcher")),
            .. RuntimeLanguageTags.Supported.Select(tag => new OptionChoice<string>(tag, LanguageLabel(tag)))
        ];
    }

    private string LanguageLabel(string tag)
    {
        if (string.Equals(tag, "auto", StringComparison.OrdinalIgnoreCase))
        {
            return _localization.Translate("option.lang_auto");
        }

        try
        {
            CultureInfo culture = CultureInfo.GetCultureInfo(tag);
            return string.IsNullOrEmpty(culture.NativeName) ? tag : $"{culture.NativeName} ({tag})";
        }
        catch (CultureNotFoundException)
        {
            return tag;
        }
    }

    private void RaiseChoices()
    {
        OnPropertyChanged(nameof(SelectedConsoleChoice));
        OnPropertyChanged(nameof(SelectedDisplayModeChoice));
        OnPropertyChanged(nameof(SelectedUpscalerChoice));
        OnPropertyChanged(nameof(SelectedFrameGenerationChoice));
        OnPropertyChanged(nameof(SelectedFrameGenPacingChoice));
        OnPropertyChanged(nameof(SelectedLowLatencyChoice));
        OnPropertyChanged(nameof(SelectedReflexChoice));
        OnPropertyChanged(nameof(SelectedFrameGenMultiplierChoice));
        OnPropertyChanged(nameof(SelectedUpscalerScaleChoice));
        OnPropertyChanged(nameof(SelectedRuntimeLanguageChoice));
    }

    private static int? ParsePositive(string text) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int mb) && mb > 0 ? mb : null;

    private void PushToState()
    {
        if (_isSyncing)
        {
            return;
        }

        string resolution = ResolutionText.Trim();
        _state.UpdateProfile(_state.Profile with
        {
            Console = SelectedConsole,
            DisplayMode = SelectedDisplayMode,
            Upscaler = SelectedUpscaler,
            FrameGeneration = SelectedFrameGeneration,
            FrameGenPacing = SelectedFrameGenPacing,
            LowLatency = SelectedLowLatency,
            Reflex = SelectedReflex,
            FrameGenMultiplier = SelectedFrameGenMultiplier,
            UpscalerScale = SelectedUpscalerScale.Length == 0 ? null : SelectedUpscalerScale,
            RuntimeLanguage = SelectedRuntimeLanguage.Length == 0 ? null : SelectedRuntimeLanguage,
            StreamBudgetMb = ParsePositive(StreamBudgetText),
            CardBudgetMb = ParsePositive(CardBudgetText),
            Resolution = resolution.Length == 0 ? null : resolution,
            HdrEnabled = HdrEnabled,
            FgHudless = FgHudless
        });
    }
}
