using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LL.App.ViewModels;

namespace LL.App.Views;

public sealed partial class FirstRunWizardView : UserControl
{
    public FirstRunWizardView() => InitializeComponent();

    private async void OnBrowseGameFolderClick(object? sender, RoutedEventArgs e)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is null)
        {
            return;
        }

        IReadOnlyList<IStorageFolder> picked = await topLevel.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { AllowMultiple = false });

        if (picked.Count > 0 && DataContext is FirstRunWizardViewModel vm)
        {
            vm.GameFolderPath = picked[0].Path.LocalPath;
        }
    }
}
