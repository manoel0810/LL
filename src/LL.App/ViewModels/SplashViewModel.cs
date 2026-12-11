using CommunityToolkit.Mvvm.ComponentModel;
using LL.Core.Localization;

namespace LL.App.ViewModels;

/// <summary>What the startup splash shows while the main window and its first data load are prepared.</summary>
public sealed partial class SplashViewModel : ObservableObject
{
    public SplashViewModel(ILocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(localization);
        VersionTag = localization.Translate(
            "app.version_tag",
            new Dictionary<string, string> { ["version"] = UpdatesViewModel.CurrentAppVersion.ToString(3) });
    }

    public string VersionTag { get; }
}
