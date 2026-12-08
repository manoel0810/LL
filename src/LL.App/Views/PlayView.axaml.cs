using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LL.App.ViewModels;

namespace LL.App.Views;

public sealed partial class PlayView : UserControl
{
    public PlayView()
    {
        InitializeComponent();
    }

    private async void OnBrowseExecutableClick(object? sender, RoutedEventArgs e)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is null)
        {
            return;
        }

        IReadOnlyList<IStorageFile> picked = await topLevel.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                AllowMultiple = false
            });

        if (picked.Count > 0 && DataContext is PlayViewModel vm)
        {
            vm.GameExecutablePath = picked[0].Path.LocalPath;
        }
    }
}
