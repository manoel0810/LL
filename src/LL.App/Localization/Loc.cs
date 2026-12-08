using System.ComponentModel;
using LL.Core.Localization;

namespace LL.App.Localization;

/// <summary>
/// Reactive Avalonia binding bridge over <see cref="ILocalizationService"/>.
/// Raises <c>Item[]</c> notifications on locale change so every View updates live without restarting.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    private static Loc? _current;
    private ILocalizationService _service;

    public Loc(ILocalizationService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
        _service.CurrentLocaleChanged += OnLocaleChanged;
    }

    public static Loc Current => _current ??= new Loc(new LocalizationResolver());

    public static void SetCurrent(ILocalizationService service)
    {
        ArgumentNullException.ThrowIfNull(service);

        if (_current is null)
        {
            _current = new Loc(service);
            return;
        }

        _current._service.CurrentLocaleChanged -= _current.OnLocaleChanged;
        _current._service = service;
        _current._service.CurrentLocaleChanged += _current.OnLocaleChanged;
        _current.RaiseIndexerChanged();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string this[string key] => _service.Translate(key);

    private void OnLocaleChanged(object? sender, EventArgs e) => RaiseIndexerChanged();

    private void RaiseIndexerChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item"));
    }
}
