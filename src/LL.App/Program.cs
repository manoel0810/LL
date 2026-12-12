using Avalonia;
using LL.Infrastructure.Maintenance;
using LL.Infrastructure.System;

namespace LL.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // A reset asked for in Settings runs here, before anything opens a file of the workspace.
        _ = WorkspaceResetService.RunPending(WorkspacePaths.CreateDefault(), TimeSpan.FromSeconds(30));
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
