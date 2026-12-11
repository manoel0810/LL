using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LL.App.ViewModels;

namespace LL.App.Views;

public sealed partial class PlayView : UserControl
{
    private PlayViewModel? _observedVm;

    public PlayView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_observedVm is not null)
        {
            _observedVm.ProcessOutputLines.CollectionChanged -= OnProcessOutputChanged;
        }

        _observedVm = DataContext as PlayViewModel;
        if (_observedVm is not null)
        {
            _observedVm.ProcessOutputLines.CollectionChanged += OnProcessOutputChanged;
        }
    }

    /// <summary>Keeps the output box pinned to the newest line unless the user scrolled up to read.</summary>
    private void OnProcessOutputChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        ScrollViewer? scroll = this.FindControl<ScrollViewer>("OutputScroll");
        if (scroll is null)
        {
            return;
        }

        bool atBottom = scroll.Offset.Y >= scroll.Extent.Height - scroll.Viewport.Height - 24;
        if (atBottom)
        {
            Dispatcher.UIThread.Post(scroll.ScrollToEnd, DispatcherPriority.Background);
        }
    }

    private async void OnCopyOutputClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PlayViewModel vm || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        await clipboard.SetTextAsync(vm.GetProcessOutputText());
        await vm.MarkOutputCopiedAsync();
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

    private async void OnCopyCliClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PlayViewModel vm || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        await clipboard.SetTextAsync(vm.CliPreview);
        await vm.MarkCliCopiedAsync();
    }

    /// <summary>"Trocar capa": a cover image for the title Play starts (adds it to "Seus títulos").</summary>
    private async void OnChangeCoverClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PlayViewModel vm || string.IsNullOrWhiteSpace(vm.GameExecutablePath))
        {
            return;
        }

        string? cover = await PickCoverAsync();
        if (cover is not null)
        {
            await vm.AddCustomTitleSlideAsync(string.Empty, vm.GameExecutablePath, cover);
        }
    }

    /// <summary>"Adicionar título": another title executable, then an optional cover.</summary>
    private async void OnAddTitleClick(object? sender, RoutedEventArgs e)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is null || DataContext is not PlayViewModel vm)
        {
            return;
        }

        IReadOnlyList<IStorageFile> pickedExe = await topLevel.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions { AllowMultiple = false });
        if (pickedExe.Count == 0)
        {
            return;
        }

        string? cover = await PickCoverAsync();
        await vm.AddCustomTitleSlideAsync(string.Empty, pickedExe[0].Path.LocalPath, cover);
    }

    private async Task<string?> PickCoverAsync()
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is null)
        {
            return null;
        }

        IReadOnlyList<IStorageFile> picked = await topLevel.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions { AllowMultiple = false, FileTypeFilter = [FilePickerFileTypes.ImageAll] });
        return picked.Count > 0 ? picked[0].Path.LocalPath : null;
    }
}
