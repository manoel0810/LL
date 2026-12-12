using Avalonia;
using LL.Infrastructure.Maintenance;
using LL.Infrastructure.System;

namespace LL.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        int exitCode = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

        // Closing for a reset: end now, so no background work keeps this process (and its open files) alive while
        // the new LL waits to clean the workspace.
        if (WorkspaceResetService.IsPending(WorkspacePaths.CreateDefault()))
        {
            Environment.Exit(exitCode);
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
