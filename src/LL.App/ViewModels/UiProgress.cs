using Avalonia;
using Avalonia.Threading;

namespace LL.App.ViewModels;

/// <summary>
/// <see cref="IProgress{T}"/> that runs its handler on the Avalonia UI thread, preserving report order;
/// runs inline when there is no running application (unit tests) or when already on the UI thread.
/// </summary>
internal sealed class UiProgress<T> : IProgress<T>
{
    private readonly Action<T> _handler;

    public UiProgress(Action<T> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _handler = handler;
    }

    public void Report(T value)
    {
        if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => _handler(value));
            return;
        }

        _handler(value);
    }
}
