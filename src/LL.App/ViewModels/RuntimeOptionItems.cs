using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using LL.App.Services;
using LL.Core.Configuration;
using LL.Core.Hardware;
using LL.Core.Localization;
using LL.Core.Runtimes;

namespace LL.App.ViewModels;

/// <summary>The runtime (and channel) a settings screen is configuring, shown as a pill above it.</summary>
public sealed record RuntimeBadge(string RuntimeId, string RuntimeLabel, string? ChannelLabel, bool IsExperimental = false, bool UsesOwnSettings = false)
{
    public bool HasChannel => !string.IsNullOrEmpty(ChannelLabel);

    public bool IsLarpCity => string.Equals(RuntimeId, RuntimeIds.LarpCity, StringComparison.OrdinalIgnoreCase);

    public bool IsLarpAmd => string.Equals(RuntimeId, RuntimeIds.LarpAmd, StringComparison.OrdinalIgnoreCase);

    public bool IsCustomRuntime => !IsLarpCity && !IsLarpAmd;

    // UsesOwnSettings: the runtime is started by its own script (VIctory Bogdy), which does not read LL's LARP_*
    // settings; the Graphics and Controls pages say so.

    /// <summary>The active installation's runtime; <c>larp-amd</c> when nothing is active or the catalog is not loaded.</summary>
    public static RuntimeBadge ForActive(ILocalizationService localization, LauncherStateStore state)
    {
        ArgumentNullException.ThrowIfNull(state);

        if (state.ActiveInstallation is { } installation)
        {
            InstallationChoice described = RuntimeText.Describe(localization, state.RuntimeCatalog, installation);
            bool ownSettings = state.RuntimeCatalog?.Find(installation.RuntimeId)?.PackageLayout.Launch is not null;
            return new RuntimeBadge(installation.RuntimeId, described.RuntimeLabel, described.ChannelLabel, described.IsExperimental, ownSettings);
        }

        RuntimeManifest? runtime = state.RuntimeCatalog?.Find(state.ActiveRuntimeId);
        return new RuntimeBadge(
            state.ActiveRuntimeId,
            runtime?.BadgeShort ?? state.ActiveRuntimeId,
            null,
            runtime?.IsExperimental ?? false,
            runtime?.PackageLayout.Launch is not null);
    }
}

/// <summary>Builds translated choices for LL's own enums (<c>enum.&lt;type&gt;.&lt;value&gt;</c> keys).</summary>
public static class OptionChoices
{
    public static IReadOnlyList<OptionChoice<T>> ForEnum<T>(ILocalizationService localization, string typeKey, IEnumerable<T> values)
        where T : struct, Enum =>
        [.. values.Select(v => new OptionChoice<T>(v, RuntimeText.TranslateOr(localization, $"enum.{typeKey}.{v.ToString().ToLowerInvariant()}", v.ToString())))];

    /// <summary>The runtime's own default first (stored as null), then the given values.</summary>
    public static IReadOnlyList<OptionChoice<T?>> WithDefault<T>(ILocalizationService localization, IEnumerable<OptionChoice<T>> values)
        where T : struct =>
        [new OptionChoice<T?>(null, localization.Translate("option.runtime_default")), .. values.Select(static v => new OptionChoice<T?>(v.Value, v.Label))];
}

/// <summary>
/// One <c>extraOptions</c> entry of the active runtime's manifest, edited in place. Only values that differ from the
/// manifest default are stored in the profile, so LarpCity's in-game menu keeps control of everything else.
/// </summary>
public sealed partial class ExtraOptionItem : ObservableObject
{
    private readonly Action<string, string?> _store;
    private bool _isLoading;

    public ExtraOptionItem(RuntimeExtraOption option, string label, string? storedValue, Action<string, string?> store)
    {
        ArgumentNullException.ThrowIfNull(option);
        ArgumentNullException.ThrowIfNull(store);

        Option = option;
        Label = label;
        _store = store;
        EnumValues = option.AllowedValues ?? [];

        Refresh(storedValue);
    }

    /// <summary>Shows <paramref name="storedValue"/> (the default when null) without writing it back.</summary>
    public void Refresh(string? storedValue)
    {
        _isLoading = true;
        try
        {
            string value = storedValue ?? Option.DefaultValue;
            BoolValue = value.Trim() is "1" or "true" or "on";
            if (!string.Equals(TextValue.Trim(), value.Trim(), StringComparison.Ordinal))
            {
                TextValue = value;
            }

            SelectedEnumValue = EnumValues.FirstOrDefault(v => string.Equals(v, value, StringComparison.OrdinalIgnoreCase)) ?? EnumValues.FirstOrDefault();
        }
        finally
        {
            _isLoading = false;
        }
    }

    public RuntimeExtraOption Option { get; }

    public string Label { get; }

    public string Key => Option.Key;

    public IReadOnlyList<string> EnumValues { get; }

    public bool IsBool => Option.Type == RuntimeOptionType.Bool;

    public bool IsEnum => Option.Type == RuntimeOptionType.Enum;

    public bool IsText => Option.Type is RuntimeOptionType.Int or RuntimeOptionType.String;

    [ObservableProperty]
    private bool _boolValue;

    [ObservableProperty]
    private string _textValue = string.Empty;

    [ObservableProperty]
    private string? _selectedEnumValue;

    partial void OnBoolValueChanged(bool value) => Store(value ? "1" : "0");

    partial void OnTextValueChanged(string value) => Store(value);

    partial void OnSelectedEnumValueChanged(string? value) => Store(value);

    private void Store(string? value)
    {
        if (_isLoading)
        {
            return;
        }

        string trimmed = value?.Trim() ?? string.Empty;
        bool isDefault = trimmed.Length == 0 || string.Equals(trimmed, Option.DefaultValue, StringComparison.OrdinalIgnoreCase) ||
                         (IsBool && (trimmed == "1") == (Option.DefaultValue.Trim() is "1" or "true" or "on"));
        _store(Option.Key, isDefault ? null : trimmed);
    }

    /// <summary>
    /// The section's options that apply to this machine, labelled from the catalog (the key when no translation exists).
    /// Rebuilds only when the runtime, machine or language changed (<paramref name="signature"/>), otherwise refreshes the
    /// values in place so a field being typed in keeps its focus.
    /// </summary>
    public static void Sync(
        ObservableCollection<ExtraOptionItem> target,
        ref string? signature,
        RuntimeManifest? runtime,
        RuntimeOptionSection section,
        LauncherStateStore state,
        ILocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(localization);

        string current = $"{runtime?.Id}|{state.Hardware?.Os}|{state.Hardware?.GpuVendor}|{localization.CurrentLocaleCode}";
        if (current == signature)
        {
            foreach (ExtraOptionItem item in target)
            {
                state.Profile.ExtraEnvironmentOptions.TryGetValue(item.Key, out string? stored);
                item.Refresh(stored);
            }

            return;
        }

        signature = current;
        Fill(target, runtime, section, state, localization);
    }

    private static void Fill(
        ObservableCollection<ExtraOptionItem> target,
        RuntimeManifest? runtime,
        RuntimeOptionSection section,
        LauncherStateStore state,
        ILocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(state);

        target.Clear();
        if (runtime is null)
        {
            return;
        }

        RuntimeLaunchContext context = new(null, state.Hardware?.Os ?? HostOs.Unknown, state.Hardware?.GpuVendor ?? GpuVendor.Unknown);
        foreach (RuntimeExtraOption option in runtime.ExtraOptions.Where(o => o.Section == section && RuntimeLaunchPlanner.AppliesTo(o, context)))
        {
            state.Profile.ExtraEnvironmentOptions.TryGetValue(option.Key, out string? stored);
            target.Add(new ExtraOptionItem(
                option,
                RuntimeText.TranslateOr(localization, option.LabelKey, option.Key),
                stored,
                (key, value) => StoreExtraOption(state, key, value)));
        }
    }

    private static void StoreExtraOption(LauncherStateStore state, string key, string? value)
    {
        Dictionary<string, string> options = new(state.Profile.ExtraEnvironmentOptions, StringComparer.Ordinal);
        if (value is null)
        {
            options.Remove(key);
        }
        else
        {
            options[key] = value;
        }

        state.UpdateProfile(state.Profile with { ExtraEnvironmentOptions = options.AsReadOnly() });
    }
}
