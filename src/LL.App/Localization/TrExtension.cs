using Avalonia.Data;
using Avalonia.Markup.Xaml;

namespace LL.App.Localization;

/// <summary>
/// XAML markup extension (<c>{loc:Tr key.name}</c>) binding any UI property reactively to <see cref="Loc.Current"/>.
/// </summary>
public sealed class TrExtension : MarkupExtension
{
    public TrExtension(string key)
    {
        Key = key;
    }

    public string Key { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding($"[{Key}]")
        {
            Source = Loc.Current,
            Mode = BindingMode.OneWay
        };
}
