using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace LL.App.Services;

/// <summary>Lets ViewModels close the desktop app (e.g. to hand over to the self-update helper).</summary>
public interface IAppShutdown
{
    public void RequestShutdown();
}

/// <summary>Shuts down the Avalonia classic desktop lifetime on the UI thread.</summary>
public sealed class AvaloniaAppShutdown : IAppShutdown
{
    public void RequestShutdown() =>
        Dispatcher.UIThread.Post(static () =>
        {
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.Shutdown();
            }
        });
}
