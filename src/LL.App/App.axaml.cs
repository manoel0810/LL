using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using LL.App.Localization;
using LL.App.Services;
using LL.App.ViewModels;
using LL.App.Views;
using LL.Core.Localization;
using LL.Infrastructure.DependencyInjection;
using LL.Infrastructure.System;
using Microsoft.Extensions.DependencyInjection;

namespace LL.App;

/// <summary>
/// Application composition root wiring <c>LL.Core</c>, <c>LL.Infrastructure</c>, and Avalonia ViewModels.
/// </summary>
public sealed partial class App : Application
{
    private ServiceProvider? _serviceProvider;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _serviceProvider = BuildServiceProvider();
            Loc.SetCurrent(_serviceProvider.GetRequiredService<ILocalizationService>());

            MainWindowViewModel mainVm = _serviceProvider.GetRequiredService<MainWindowViewModel>();
            MainWindow window = new()
            {
                DataContext = mainVm
            };
            desktop.MainWindow = window;
            desktop.Exit += (_, _) => _serviceProvider?.Dispose();

            _ = InitializeStartupAsync(mainVm);
        }

        base.OnFrameworkInitializationCompleted();
    }

    public static ServiceProvider BuildServiceProvider(WorkspacePaths? workspacePaths = null)
    {
        ServiceCollection services = new();
        services.AddLlServices(workspacePaths);

        services.AddSingleton<IAppShutdown, AvaloniaAppShutdown>();
        services.AddSingleton<LauncherStateStore>();
        services.AddSingleton<SaveBackupsViewModel>();
        services.AddSingleton<PlayViewModel>();
        services.AddSingleton<GraphicsViewModel>();
        services.AddSingleton<ControlsViewModel>();
        services.AddSingleton<UpdatesViewModel>();
        services.AddSingleton<DiagnosticsViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<FirstRunWizardViewModel>();
        services.AddSingleton<MainWindowViewModel>();

        return services.BuildServiceProvider();
    }

    private static async Task InitializeStartupAsync(MainWindowViewModel mainVm)
    {
        try
        {
            await mainVm.InitializeAsync().ConfigureAwait(false);
        }
        catch
        {
            // Startup probes must never crash the desktop UI.
        }
    }
}
