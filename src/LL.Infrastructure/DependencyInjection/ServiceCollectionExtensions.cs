using LL.Core.Abstractions;
using LL.Core.Diagnostics;
using LL.Core.Localization;
using LL.Core.Presets;
using LL.Core.Runtimes;
using LL.Core.Saves;
using LL.Infrastructure.Configuration;
using LL.Infrastructure.Diagnostics;
using LL.Infrastructure.Execution;
using LL.Infrastructure.Hardware;
using LL.Infrastructure.Localization;
using LL.Infrastructure.Platform;
using LL.Infrastructure.Maintenance;
using LL.Infrastructure.Runtimes;
using LL.Infrastructure.Saves;
using LL.Infrastructure.Security;
using LL.Infrastructure.System;
using LL.Infrastructure.Updates;
using Microsoft.Extensions.DependencyInjection;

namespace LL.Infrastructure.DependencyInjection;

/// <summary>
/// Explicit dependency injection registration for <c>LL.Core</c> and <c>LL.Infrastructure</c>.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddLlServices(
        this IServiceCollection services,
        WorkspacePaths? workspacePaths = null,
        LarpRepositoryOptions? larpRepositoryOptions = null,
        SelfUpdateRepositoryOptions? selfUpdateRepositoryOptions = null,
        LarpRunnerOptions? runnerOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        WorkspacePaths paths = workspacePaths ?? WorkspacePaths.CreateDefault();

        services.AddSingleton(paths);
        services.AddSingleton(larpRepositoryOptions ?? new LarpRepositoryOptions());
        services.AddSingleton(selfUpdateRepositoryOptions ?? new SelfUpdateRepositoryOptions());
        services.AddSingleton(runnerOptions ?? new LarpRunnerOptions());

        services.AddSingleton<ISmartPresetEngine, SmartPresetEngine>();
        services.AddSingleton<ICrashAdvisor, CrashAdvisor>();
        services.AddSingleton<ILocalizationService>(_ => new LocalizationResolver(LocalizationResolver.DefaultBaselineLocale));

        services.AddSingleton<IProcessExecutor, SystemProcessExecutor>();
        services.AddSingleton<HttpClient>(_ => new HttpClient { Timeout = TimeSpan.FromSeconds(30) });
        services.AddSingleton<IGitHubReleaseClient, GitHubReleaseClient>();

        services.AddSingleton<IConfigSerializer, FileConfigSerializer>();
        services.AddSingleton<IUserSettingsStore, JsonUserSettingsStore>();
        services.AddSingleton<ILocaleLoader, JsonLocaleLoader>();
        services.AddSingleton<IHardwareDetector, HardwareDetector>();
        services.AddSingleton<IRuntimeCatalogService, JsonRuntimeCatalogService>();
        services.AddSingleton<IRuntimeCatalogSyncService, RuntimeCatalogSyncService>();
        services.AddSingleton<IRuntimeConfigStore>(sp => new RuntimeConfigStore(sp.GetRequiredService<WorkspacePaths>()));
        services.AddSingleton<IRuntimeOptionsStore, RuntimeOptionsStore>();
        services.AddSingleton(_ => RuntimeAdapterRegistry.CreateDefault());
        services.AddSingleton<ILarpRuntimeManager>(sp => new LarpRuntimeManager(
            sp.GetRequiredService<WorkspacePaths>(),
            useRecycleBin: true,
            sp.GetRequiredService<IRuntimeCatalogService>()));
        services.AddSingleton(sp => new RuntimePackageSetup(sp.GetRequiredService<IProcessExecutor>()));
        services.AddSingleton<IErrorReporter>(sp => new SentryErrorReporter(new ErrorReportingOptions(
            CacheDirectory: Path.Combine(sp.GetRequiredService<WorkspacePaths>().WorkspaceDirectory, "error-reports"),
#if DEBUG
            Environment: "development")));
#else
            Environment: "production")));
#endif
        services.AddSingleton<ILarpUpdateService>(sp => new LarpUpdateService(
            sp.GetRequiredService<IGitHubReleaseClient>(),
            sp.GetRequiredService<ILarpRuntimeManager>(),
            sp.GetRequiredService<WorkspacePaths>(),
            sp.GetService<LarpRepositoryOptions>(),
            sp.GetService<RuntimeAdapterRegistry>(),
            sp.GetRequiredService<RuntimePackageSetup>()));
        services.AddSingleton<ISelfUpdateService, SelfUpdateService>();
        services.AddSingleton<ISuccessorInstallerService, BeyoundLarpInstallerService>();
        services.AddSingleton<ILarpProcessRunner>(sp => new LarpProcessRunner(
            sp.GetRequiredService<IProcessExecutor>(),
            sp.GetRequiredService<WorkspacePaths>(),
            sp.GetRequiredService<LarpRunnerOptions>(),
            sp.GetRequiredService<ILarpRuntimeManager>(),
            sp.GetRequiredService<IRuntimeCatalogService>(),
            sp.GetRequiredService<IRuntimeConfigStore>()));
        services.AddSingleton<IFileHasher, Sha256FileHasher>();
        services.AddSingleton<IGameIntegrityService, GameIntegrityService>();
        services.AddSingleton<ISaveBackupService>(sp => new ZipSaveBackupService(sp.GetRequiredService<WorkspacePaths>()));
        services.AddSingleton<IWorkspaceResetService>(sp => new WorkspaceResetService(
            sp.GetRequiredService<WorkspacePaths>(),
            sp.GetRequiredService<ISaveBackupService>()));
        services.AddSingleton<ILogBundler, LogBundler>();
        services.AddSingleton<IPlatformShell, PlatformShell>();

        return services;
    }
}
