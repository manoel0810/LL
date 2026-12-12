using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using LL.App.Localization;
using LL.App.Services;
using LL.App.ViewModels;
using LL.App.Views;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Diagnostics;
using LL.Core.Localization;
using LL.Infrastructure.DependencyInjection;
using LL.Core.Maintenance;
using LL.Infrastructure.Diagnostics;
using LL.Infrastructure.Maintenance;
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
            ILocalizationService localization = _serviceProvider.GetRequiredService<ILocalizationService>();
            Loc.SetCurrent(localization);

            desktop.Exit += (_, _) => _serviceProvider?.Dispose();
            Dispatcher.UIThread.Post(() => _ = StartAsync(desktop, _serviceProvider, localization));
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Longest the splash waits for the first load (sizes, hardware, news feed) before the window opens anyway.</summary>
    private static readonly TimeSpan SplashMaxWait = TimeSpan.FromSeconds(6);

    /// <summary>Longest a reset waits for the LL that asked for it to close.</summary>
    private static readonly TimeSpan ResetWaitForPrevious = TimeSpan.FromSeconds(20);

    private static async Task StartAsync(
        IClassicDesktopStyleApplicationLifetime desktop,
        ServiceProvider serviceProvider,
        ILocalizationService localization)
    {
        // The splash's texts come from locales/*.json and the user's language and theme: load those few small files
        // first, so it never shows [missing:...] keys or the wrong theme.
        await PrepareSplashAsync(serviceProvider, localization).ConfigureAwait(true);
        SplashViewModel splashVm = new(localization);
        SplashWindow splash = new() { DataContext = splashVm };
        desktop.MainWindow = splash;
        splash.Show();

        // Let the splash paint before every view is built behind it.
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);

        // A reset asked for in Settings runs here, on the splash, before any service opens a file of the workspace.
        WorkspacePaths paths = serviceProvider.GetRequiredService<WorkspacePaths>();
        if (WorkspaceResetService.IsPending(paths))
        {
            splashVm.BeginReset();
            Progress<WorkspaceResetProgress> progress = new(splashVm.ReportReset);
            await Task.Run(() => WorkspaceResetService.RunPending(paths, ResetWaitForPrevious, progress)).ConfigureAwait(true);
            splashVm.EndReset();
        }

        // An exception that escapes the UI thread is reported (when the user allows it) and then ends the app as before;
        // the SDK itself catches what escapes other threads and tasks.
        IErrorReporter reporter = serviceProvider.GetRequiredService<IErrorReporter>();
        Dispatcher.UIThread.UnhandledException += (_, e) => reporter.ReportException(e.Exception, "ui-thread");

        await ShowMainWindowAsync(desktop, splash, serviceProvider).ConfigureAwait(true);
    }

    /// <summary>Loads the locale files and applies the saved language and theme; the splash needs them before it opens.</summary>
    public static async Task PrepareSplashAsync(IServiceProvider serviceProvider, ILocalizationService localization)
    {
        try
        {
            Result<IReadOnlyList<LocaleCatalog>> catalogs = await serviceProvider.GetRequiredService<ILocaleLoader>().LoadAllAsync().ConfigureAwait(true);
            if (catalogs.IsSuccess && catalogs.Value.Count > 0)
            {
                localization.LoadCatalogs(catalogs.Value);
            }

            Result<UserSettings> settings = await serviceProvider.GetRequiredService<IUserSettingsStore>().LoadAsync().ConfigureAwait(true);
            if (settings.IsSuccess)
            {
                if (!string.IsNullOrWhiteSpace(settings.Value.LocaleCode))
                {
                    localization.SetLocale(settings.Value.LocaleCode);
                }

                if (Current is { } app)
                {
                    app.RequestedThemeVariant = SettingsViewModel.ToThemeVariant(settings.Value.Theme);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The main window loads the same files again and reports problems there.
        }
    }

    private static async Task ShowMainWindowAsync(
        IClassicDesktopStyleApplicationLifetime desktop,
        SplashWindow splash,
        ServiceProvider serviceProvider)
    {
        MainWindowViewModel mainVm = serviceProvider.GetRequiredService<MainWindowViewModel>();
        MainWindow window = new()
        {
            DataContext = mainVm
        };

        // Theme, language and installations are ready before the window appears; a slow network does not hold it.
        Task startup = InitializeStartupAsync(mainVm, serviceProvider.GetRequiredService<ErrorReportingCoordinator>());
        await Task.WhenAny(startup, Task.Delay(SplashMaxWait)).ConfigureAwait(true);

        desktop.MainWindow = window;
        window.Show();
        window.Activate();
        splash.Close();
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
        services.AddSingleton<RuntimeOptionsViewModel>();
        services.AddSingleton<UpdatesViewModel>();
        services.AddSingleton<DiagnosticsViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<FirstRunWizardViewModel>();
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton(sp => new ErrorReportingCoordinator(
            sp.GetRequiredService<IErrorReporter>(),
            sp.GetRequiredService<LauncherStateStore>(),
            ErrorReportingOptions.CurrentAppVersion()));

        return services.BuildServiceProvider();
    }

    private static async Task InitializeStartupAsync(MainWindowViewModel mainVm, ErrorReportingCoordinator errorReporting)
    {
        try
        {
            await mainVm.InitializeAsync().ConfigureAwait(false);
        }
        catch
        {
            // Startup probes must never crash the desktop UI.
        }

        // After the settings are loaded: reports start only if the user already allowed them.
        try
        {
            errorReporting.Start();
        }
        catch
        {
            // Startup probes must never crash the desktop UI.
        }
    }
}
