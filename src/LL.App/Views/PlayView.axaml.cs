using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LL.App.ViewModels;

namespace LL.App.Views;

public sealed partial class PlayView : UserControl
{
    private readonly DispatcherTimer _carouselTimer;
    private bool _isPointerOverCarousel;

    public PlayView()
    {
        InitializeComponent();

        _carouselTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(6)
        };
        _carouselTimer.Tick += (_, _) =>
        {
            if (!_isPointerOverCarousel && DataContext is PlayViewModel vm)
            {
                vm.NextSlideCommand.Execute(null);
            }
        };
        AttachedToVisualTree += (_, _) => _carouselTimer.Start();
        DetachedFromVisualTree += (_, _) => _carouselTimer.Stop();
    }

    private void OnCarouselPointerEntered(object? sender, PointerEventArgs e) =>
        _isPointerOverCarousel = true;

    private void OnCarouselPointerExited(object? sender, PointerEventArgs e) =>
        _isPointerOverCarousel = false;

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

    private async void OnBrowseLarpFolderClick(object? sender, RoutedEventArgs e)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is null)
        {
            return;
        }

        IReadOnlyList<IStorageFolder> picked = await topLevel.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions
            {
                AllowMultiple = false
            });

        if (picked.Count > 0 && DataContext is PlayViewModel vm)
        {
            vm.LocalInstallationPathInput = picked[0].Path.LocalPath;
            await vm.ImportLocalInstallationCommand.ExecuteAsync(null);
        }
    }

    private async void OnAddTitleCoverClick(object? sender, RoutedEventArgs e)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is null || DataContext is not PlayViewModel vm)
        {
            return;
        }

        string exePath = vm.GameExecutablePath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            IReadOnlyList<IStorageFile> pickedExe = await topLevel.StorageProvider.OpenFilePickerAsync(
                new FilePickerOpenOptions { AllowMultiple = false });
            if (pickedExe.Count == 0)
            {
                return;
            }
            exePath = pickedExe[0].Path.LocalPath;
        }

        IReadOnlyList<IStorageFile> pickedCover = await topLevel.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                AllowMultiple = false,
                FileTypeFilter = [FilePickerFileTypes.ImageAll]
            });

        string? coverPath = pickedCover.Count > 0 ? pickedCover[0].Path.LocalPath : null;
        string title = Path.GetFileNameWithoutExtension(exePath);
        await vm.AddCustomTitleSlideAsync(title, exePath, coverPath);
    }
}
