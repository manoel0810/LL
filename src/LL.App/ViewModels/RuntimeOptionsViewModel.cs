using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LL.App.Services;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Hardware;
using LL.Core.Localization;
using LL.Core.Runtimes;
using LL.Core.Updates;

namespace LL.App.ViewModels;

/// <summary>
/// The options the active runtime's own launcher declares (<c>launcher-options.json</c>, larp-amd from 4.7 on), on
/// their own page: grouped as the runtime groups them, offered only on the card they are for, idle while another
/// option makes them do nothing, and saved where the runtime reads them as soon as they change. Options LL already
/// sets in its own pages are left out, so no value is set in two places. The rows' text is the runtime's own.
/// </summary>
public sealed partial class RuntimeOptionsViewModel : ViewModelBase
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(350);

    private readonly LauncherStateStore _state;
    private readonly IRuntimeOptionsStore _store;
    private readonly ILocalizationService _localization;
    private readonly Dictionary<string, string> _pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RuntimeOptionRowItem> _rows = new(StringComparer.Ordinal);
    private Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private RuntimeOptionsSnapshot? _snapshot;
    private LocalLarpInstallation? _loadedFor;
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly Lock _rowsLock = new();
    private CancellationTokenSource? _saveDelay;

    public RuntimeOptionsViewModel(LauncherStateStore state, IRuntimeOptionsStore store, ILocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(localization);
        _state = state;
        _store = store;
        _localization = localization;

        // The store raises these from whichever thread saved or loaded: the rows are rebuilt on the UI thread.
        _state.PropertyChanged += (sender, e) => OnUi(() => OnStatePropertyChanged(sender, e));
        _state.StateChanged += (_, _) => OnUi(RefreshRows);
        _localization.CurrentLocaleChanged += (_, _) => OnUi(Rebuild);
    }

    public ObservableCollection<RuntimeOptionTabItem> Tabs { get; } = [];

    public ObservableCollection<RuntimeOptionGroupItem> VisibleGroups { get; } = [];

    [ObservableProperty]
    private RuntimeBadge _activeRuntime = new(RuntimeIds.LarpAmd, RuntimeIds.LarpAmd, null);

    [ObservableProperty]
    private bool _hasManifest;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _emptyText = string.Empty;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _setByLauncherText = string.Empty;

    [ObservableProperty]
    private string _saveStatus = string.Empty;

    [ObservableProperty]
    private bool _saveFailed;

    public bool HasNoManifest => !HasManifest && !IsLoading;

    public bool HasSetByLauncher => SetByLauncherText.Length > 0;

    public bool HasNoResults => HasManifest && VisibleGroups.Count == 0;

    partial void OnHasManifestChanged(bool value) => OnPropertyChanged(nameof(HasNoManifest));

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(HasNoManifest));

    partial void OnSetByLauncherTextChanged(string value) => OnPropertyChanged(nameof(HasSetByLauncher));

    partial void OnSearchTextChanged(string value) => ShowRows();

    /// <summary>Reads the files again (the in-game menu writes <c>settings.ini</c> while the game runs).</summary>
    public Task ActivateAsync(CancellationToken cancellationToken = default) => LoadAsync(force: true, cancellationToken);

    [RelayCommand]
    private void SelectTab(RuntimeOptionTabItem? tab)
    {
        if (tab is null)
        {
            return;
        }

        foreach (RuntimeOptionTabItem item in Tabs)
        {
            item.IsSelected = ReferenceEquals(item, tab);
        }

        SearchText = string.Empty;
        ShowRows();
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    private static void OnUi(Action action)
    {
        if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(action);
        }
        else
        {
            action();
        }
    }

    private void OnStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LauncherStateStore.ActiveInstallation))
        {
            _ = LoadSafeAsync(force: false);
        }
        else if (e.PropertyName == nameof(LauncherStateStore.Hardware))
        {
            Rebuild();
        }
    }

    private async Task LoadSafeAsync(bool force)
    {
        try
        {
            await LoadAsync(force, CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            HasManifest = false;
            EmptyText = _localization.Translate("runtime_options.load_failed", new Dictionary<string, string> { ["reason"] = ex.Message });
        }
    }

    /// <summary>One load at a time: an installation switch and opening the page may ask together.</summary>
    private async Task LoadAsync(bool force, CancellationToken cancellationToken)
    {
        await _loadGate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            await LoadOnceAsync(force, cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            _loadGate.Release();
        }
    }

    private async Task LoadOnceAsync(bool force, CancellationToken cancellationToken)
    {
        LocalLarpInstallation? installation = _state.ActiveInstallation;
        ActiveRuntime = RuntimeBadge.ForActive(_localization, _state);
        if (!force && ReferenceEquals(installation, _loadedFor) && _snapshot is not null)
        {
            return;
        }

        await FlushAsync(cancellationToken).ConfigureAwait(true);
        if (installation is null)
        {
            Apply(null, null);
            return;
        }

        IsLoading = true;
        try
        {
            Result<RuntimeOptionsSnapshot?> loaded = await _store.LoadAsync(installation, cancellationToken).ConfigureAwait(true);
            if (loaded.IsFailure)
            {
                Apply(installation, null);
                EmptyText = _localization.Translate("runtime_options.load_failed", new Dictionary<string, string> { ["reason"] = loaded.Error!.Message });
                return;
            }

            Apply(installation, loaded.Value);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void Apply(LocalLarpInstallation? installation, RuntimeOptionsSnapshot? snapshot)
    {
        _loadedFor = installation;
        _snapshot = snapshot;
        _values = snapshot is null ? new(StringComparer.Ordinal) : new(snapshot.Values, StringComparer.Ordinal);
        HasManifest = snapshot is not null;
        EmptyText = installation is null
            ? _localization.Translate("runtime_options.empty_no_installation")
            : _localization.Translate("runtime_options.empty_not_declared", new Dictionary<string, string> { ["runtime"] = ActiveRuntime.RuntimeLabel });
        SaveStatus = string.Empty;
        SaveFailed = false;
        Rebuild();
    }

    /// <summary>Builds the rows of the loaded manifest for this card, keeping the selected tab.</summary>
    private void Rebuild()
    {
        lock (_rowsLock)
        {
            RebuildCore();
        }
    }

    private void RebuildCore()
    {
        string? selected = Tabs.FirstOrDefault(static t => t.IsSelected)?.Name;
        Tabs.Clear();
        _rows.Clear();

        if (_snapshot is { } snapshot)
        {
            GpuVendor card = _state.Hardware?.GpuVendor ?? GpuVendor.Unknown;
            foreach (RuntimeOptionTab tab in snapshot.Manifest.Tabs)
            {
                List<RuntimeOptionGroupItem> groups = [];
                foreach (RuntimeOptionGroup group in tab.Sections)
                {
                    List<RuntimeOptionRowItem> rows = [];
                    foreach (RuntimeOptionRow row in group.Rows.Where(r => RuntimeOptionRules.IsForCard(r, card)))
                    {
                        if (!_rows.TryGetValue(row.Id, out RuntimeOptionRowItem? item))
                        {
                            item = new RuntimeOptionRowItem(row, _localization, card, snapshot.GameDefaults, OnRowChanged);
                            _rows[row.Id] = item;
                        }

                        rows.Add(item);
                    }

                    if (rows.Count > 0)
                    {
                        groups.Add(new RuntimeOptionGroupItem(group.Name, tab.Name, rows));
                    }
                }

                if (groups.Count > 0)
                {
                    Tabs.Add(new RuntimeOptionTabItem(tab.Name, groups));
                }
            }
        }

        RuntimeOptionTabItem? keep = Tabs.FirstOrDefault(t => t.Name == selected) ?? Tabs.FirstOrDefault();
        if (keep is not null)
        {
            keep.IsSelected = true;
        }

        RefreshRowsCore();
    }

    /// <summary>Values, idle reasons and what LL sets itself (the profile may have changed).</summary>
    private void RefreshRows()
    {
        lock (_rowsLock)
        {
            RefreshRowsCore();
        }
    }

    private void RefreshRowsCore()
    {
        if (_snapshot is null)
        {
            SetByLauncherText = string.Empty;
            ShowRows();
            return;
        }

        Result<LarpInvocationPlan> plan = _state.BuildInvocationPlan(
            string.IsNullOrWhiteSpace(_state.GameExecutablePath) ? "game.exe" : _state.GameExecutablePath);
        IReadOnlyCollection<string> writtenKeys = plan.IsSuccess ? [.. plan.Value.OptionsIniValues.Keys] : [];
        Dictionary<string, string> environment = new(_snapshot.OptionsEnvironment, StringComparer.Ordinal);
        if (plan.IsSuccess)
        {
            foreach (KeyValuePair<string, string> kvp in plan.Value.EnvironmentVariables)
            {
                environment[kvp.Key] = kvp.Value;
            }
        }

        int setByLauncher = 0;
        foreach (RuntimeOptionRowItem item in _rows.Values)
        {
            item.IsSetByLauncher = RuntimeOptionOverrides.IsSetByLauncher(item.Row, writtenKeys, environment);
            setByLauncher += item.IsSetByLauncher ? 1 : 0;
            item.Load(_values.TryGetValue(item.Row.Id, out string? value) ? value : RuntimeOptionRules.DefaultOf(item.Row));
            item.IdleReason = RuntimeOptionRules.IdleReason(item.Row, _values, _snapshot.GameDefaults);
        }

        SetByLauncherText = setByLauncher == 0
            ? string.Empty
            : _localization.Translate("runtime_options.set_by_launcher", new Dictionary<string, string> { ["count"] = setByLauncher.ToString(System.Globalization.CultureInfo.CurrentCulture) });
        ShowRows();
    }

    /// <summary>The selected tab's groups, or every row that matches the search (across tabs).</summary>
    private void ShowRows()
    {
        VisibleGroups.Clear();
        string query = SearchText.Trim();
        if (query.Length > 0)
        {
            foreach (RuntimeOptionTabItem tab in Tabs)
            {
                foreach (RuntimeOptionGroupItem group in tab.Groups)
                {
                    List<RuntimeOptionRowItem> hits = [.. group.Rows.Where(r => !r.IsSetByLauncher && r.Matches(query))];
                    if (hits.Count > 0)
                    {
                        VisibleGroups.Add(new RuntimeOptionGroupItem(group.Title, tab.Name, hits, showTab: true));
                    }
                }
            }
        }
        else if (Tabs.FirstOrDefault(static t => t.IsSelected) is { } selected)
        {
            foreach (RuntimeOptionGroupItem group in selected.Groups)
            {
                List<RuntimeOptionRowItem> shown = [.. group.Rows.Where(static r => !r.IsSetByLauncher)];
                if (shown.Count > 0)
                {
                    VisibleGroups.Add(shown.Count == group.Rows.Count ? group : new RuntimeOptionGroupItem(group.Title, group.TabName, shown));
                }
            }
        }

        OnPropertyChanged(nameof(HasNoResults));
    }

    private void OnRowChanged(RuntimeOptionRowItem item, string value)
    {
        if (_loadedFor is null || _snapshot is null)
        {
            return;
        }

        _values[item.Row.Id] = value;
        _pending[item.Row.Id] = value;
        foreach (RuntimeOptionRowItem row in _rows.Values)
        {
            row.IdleReason = RuntimeOptionRules.IdleReason(row.Row, _values, _snapshot.GameDefaults);
        }

        _ = SaveSoonAsync();
    }

    private async Task SaveSoonAsync()
    {
        _saveDelay?.Cancel();
        _saveDelay = new CancellationTokenSource();
        CancellationToken token = _saveDelay.Token;
        try
        {
            await Task.Delay(SaveDelay, token).ConfigureAwait(true);
            await FlushAsync(CancellationToken.None).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // A newer change restarted the wait.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SaveFailed = true;
            SaveStatus = _localization.Translate("runtime_options.save_failed", new Dictionary<string, string> { ["reason"] = ex.Message });
        }
    }

    private async Task FlushAsync(CancellationToken cancellationToken)
    {
        if (_pending.Count == 0 || _loadedFor is not { } installation)
        {
            return;
        }

        Dictionary<string, string> changes = new(_pending, StringComparer.Ordinal);
        _pending.Clear();
        Result saved = await _store.SaveAsync(installation, changes, cancellationToken).ConfigureAwait(true);
        SaveFailed = saved.IsFailure;
        SaveStatus = saved.IsSuccess
            ? _localization.Translate("runtime_options.saved")
            : _localization.Translate("runtime_options.save_failed", new Dictionary<string, string> { ["reason"] = saved.Error!.Message });
    }
}

/// <summary>One tab of the runtime's options, as a chip above the list.</summary>
public sealed partial class RuntimeOptionTabItem(string name, IReadOnlyList<RuntimeOptionGroupItem> groups) : ObservableObject
{
    public string Name { get; } = name;

    public IReadOnlyList<RuntimeOptionGroupItem> Groups { get; } = groups;

    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>A section of a tab (or of the search results, which name their tab).</summary>
public sealed class RuntimeOptionGroupItem(string title, string tabName, IReadOnlyList<RuntimeOptionRowItem> rows, bool showTab = false)
{
    public string Title { get; } = title;

    public string TabName { get; } = tabName;

    public bool ShowTab { get; } = showTab;

    public IReadOnlyList<RuntimeOptionRowItem> Rows { get; } = rows;
}

/// <summary>
/// One declared option, edited in place: a list of its choices, a slider over them, or a text box (keys, numbers
/// that follow the option's own pattern, free switches). An invalid text is shown as such and not saved.
/// </summary>
public sealed partial class RuntimeOptionRowItem : ObservableObject
{
    private readonly Action<RuntimeOptionRowItem, string> _changed;
    private bool _isLoading;
    private string _value = string.Empty;

    public RuntimeOptionRowItem(
        RuntimeOptionRow row,
        ILocalizationService localization,
        GpuVendor card,
        IReadOnlyDictionary<string, string> gameDefaults,
        Action<RuntimeOptionRowItem, string> changed)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(gameDefaults);
        Row = row;
        _changed = changed;

        IsText = row.IsFreeText || row.CustomPattern is not null || row.Choices.Count == 0;
        IsSlider = !IsText && row.IsSlider && row.Choices.Count > 1;
        IsChoice = !IsText && !IsSlider;

        List<string> values = [.. row.Choices.Where(c => RuntimeOptionRules.IsChoiceForCard(row, c, card))];
        if (row.Source == RuntimeOptionSource.Settings && row.Default is null && !values.Contains("default"))
        {
            values.Insert(0, "default");
        }

        Choices = [.. values.Select(v => new OptionChoice<string>(v, NameOf(v, row, localization, gameDefaults)))];
        Placeholder = row.Placeholder ?? (row.Choices.Count > 0 ? string.Join(", ", row.Choices) : string.Empty);
        RecommendedText = row.Recommended is { } rec
            ? localization.Translate("runtime_options.recommended", new Dictionary<string, string> { ["value"] = NameOf(rec, row, localization, gameDefaults) })
            : string.Empty;
        SliderMaximum = Math.Max(0, Choices.Count - 1);
    }

    public RuntimeOptionRow Row { get; }

    public string Label => Row.Label;

    public string? About => Row.About;

    public bool HasAbout => !string.IsNullOrWhiteSpace(Row.About);

    public string Key => Row.Key;

    public bool NeedsRestart => Row.NeedsRestart;

    public bool IsChoice { get; }

    public bool IsSlider { get; }

    public bool IsText { get; }

    public IReadOnlyList<OptionChoice<string>> Choices { get; }

    public string Placeholder { get; }

    public string RecommendedText { get; }

    public bool HasRecommendation => RecommendedText.Length > 0;

    public double SliderMaximum { get; }

    [ObservableProperty]
    private OptionChoice<string>? _selectedChoice;

    [ObservableProperty]
    private double _sliderIndex;

    [ObservableProperty]
    private string _textValue = string.Empty;

    [ObservableProperty]
    private bool _isTextInvalid;

    [ObservableProperty]
    private bool _isSetByLauncher;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private string? _idleReason;

    public bool IsIdle => IdleReason is not null;

    public string SliderValueText => Choices.Count == 0 ? string.Empty : Choices[Math.Clamp((int)Math.Round(SliderIndex), 0, Choices.Count - 1)].Label;

    public bool Matches(string query) =>
        Label.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
        (About?.Contains(query, StringComparison.CurrentCultureIgnoreCase) ?? false) ||
        Key.Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>Shows a value read from the files without saving it back.</summary>
    public void Load(string value)
    {
        _isLoading = true;
        try
        {
            _value = value;
            TextValue = value;
            IsTextInvalid = false;
            OptionChoice<string>? choice = Choices.FirstOrDefault(c => string.Equals(c.Value, value, StringComparison.OrdinalIgnoreCase));
            SelectedChoice = choice;
            SliderIndex = choice is null ? 0 : Choices.ToList().IndexOf(choice);
            OnPropertyChanged(nameof(SliderValueText));
        }
        finally
        {
            _isLoading = false;
        }
    }

    partial void OnSelectedChoiceChanged(OptionChoice<string>? value)
    {
        if (!_isLoading && IsChoice && value is not null)
        {
            Commit(value.Value);
        }
    }

    partial void OnSliderIndexChanged(double value)
    {
        OnPropertyChanged(nameof(SliderValueText));
        int index = (int)Math.Round(value);
        if (!_isLoading && IsSlider && index >= 0 && index < Choices.Count)
        {
            Commit(Choices[index].Value);
        }
    }

    partial void OnTextValueChanged(string value)
    {
        if (_isLoading || !IsText)
        {
            return;
        }

        string trimmed = value.Trim();
        string candidate = trimmed.Length == 0 && Row.Source == RuntimeOptionSource.Controls ? "none" : trimmed;
        IsTextInvalid = !RuntimeOptionRules.IsValid(Row, candidate);
        if (!IsTextInvalid)
        {
            Commit(candidate);
        }
    }

    private void Commit(string value)
    {
        if (string.Equals(value, _value, StringComparison.Ordinal))
        {
            return;
        }

        _value = value;
        _changed(this, value);
    }

    private static string NameOf(string value, RuntimeOptionRow row, ILocalizationService localization, IReadOnlyDictionary<string, string> gameDefaults)
    {
        if (row.ChoiceNames.TryGetValue(value, out string? name) && name.Length > 0)
        {
            return name;
        }

        if (value == "default" && row.Source == RuntimeOptionSource.Settings)
        {
            return gameDefaults.TryGetValue(row.Key, out string? own)
                ? localization.Translate("runtime_options.game_default_value", new Dictionary<string, string> { ["value"] = own })
                : localization.Translate("runtime_options.game_default");
        }

        return value;
    }
}
