using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using LL.App;
using LL.App.Localization;
using LL.App.Services;
using LL.App.ViewModels;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Diagnostics;
using LL.Core.Hardware;
using LL.Core.Localization;
using LL.Core.Presets;
using LL.Core.Updates;
using LL.Infrastructure.System;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace LL.Tests.Ui;

[Collection("UiGlobals")]
public sealed partial class AppViewModelsAndGovernanceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ll-app-test-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void BuildServiceProvider_ResolvesFullUiAndDomainGraph()
    {
        WorkspacePaths paths = new(_tempDir, _tempDir);
        using ServiceProvider provider = global::LL.App.App.BuildServiceProvider(paths);

        MainWindowViewModel mainVm = provider.GetRequiredService<MainWindowViewModel>();

        Assert.NotNull(mainVm.Play);
        Assert.NotNull(mainVm.Graphics);
        Assert.NotNull(mainVm.Controls);
        Assert.NotNull(mainVm.Updates);
        Assert.NotNull(mainVm.Diagnostics);
        Assert.NotNull(mainVm.Settings);
        Assert.Equal(LauncherSection.Play, mainVm.ActiveSection);
        Assert.True(mainVm.IsPlayActive);
    }

    [Fact]
    public void LocAndTrExtension_WhenLocaleChanges_RaisesIndexerNotificationAndUpdatesValue()
    {
        LocalizationResolver resolver = new();
        resolver.LoadCatalogs(
        [
            new LocaleCatalog(
                new LocaleDescriptor("pt-BR", "Português (Brasil)", "Portuguese (Brazil)"),
                new Dictionary<string, string> { ["nav.play"] = "Jogar" }),
            new LocaleCatalog(
                new LocaleDescriptor("en-US", "English (US)", "English (US)"),
                new Dictionary<string, string> { ["nav.play"] = "Play" })
        ]);

        Loc.SetCurrent(resolver);
        List<string?> changedProps = [];
        Loc.Current.PropertyChanged += (_, e) => changedProps.Add(e.PropertyName);

        Assert.Equal("Jogar", Loc.Current["nav.play"]);

        resolver.SetLocale("en-US");

        Assert.Equal("Play", Loc.Current["nav.play"]);
        Assert.Contains("Item[]", changedProps);

        TrExtension ext = new("nav.play");
        Assert.Equal("nav.play", ext.Key);
    }

    [Fact]
    public async Task PlayAndDiagnosticsViewModels_RecommendedPresetAndFailedExit_TriggerCrashAdvice()
    {
        IHardwareDetector hwDetector = Substitute.For<IHardwareDetector>();
        hwDetector.DetectAsync(Arg.Any<CancellationToken>())
            .Returns(Result<HardwareProfile>.Success(new HardwareProfile(
                HostOs.Windows,
                "Ryzen 7 5800X3D",
                16,
                32_768,
                16_384,
                "AMD Radeon RX 7800 XT",
                GpuVendor.Amd,
                GpuArchitecture.AmdRdna3,
                16_384,
                "24.12.1",
                "0x747E",
                true)));

        ILarpProcessRunner runner = Substitute.For<ILarpProcessRunner>();
        runner.RunAsync(Arg.Any<string>(), Arg.Any<LarpInvocationPlan>(), Arg.Any<IProgress<string>?>(), Arg.Any<CancellationToken>())
            .Returns(Result<int>.Success(-2005270523));

        IConfigSerializer configSerializer = Substitute.For<IConfigSerializer>();
        configSerializer.LoadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result<IniDocument>.Success(IniDocument.Empty()));
        configSerializer.SaveAsync(Arg.Any<string>(), Arg.Any<IniDocument>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        WorkspacePaths paths = new(_tempDir, _tempDir);
        LauncherStateStore state = new(configSerializer, Substitute.For<IUserSettingsStore>(), paths);
        state.UpdateActiveRuntimeTag("amd-4.6");

        LocalizationResolver localization = new();
        localization.LoadCatalogs([
            new LocaleCatalog(
                new LocaleDescriptor("pt-BR", "Português (Brasil)", "Portuguese (Brazil)"),
                new Dictionary<string, string>
                {
                    ["play.status_idle"] = "Idle",
                    ["play.launching"] = "Launching",
                    ["play.status_exited_error"] = "Exited {exitCode}",
                    ["play.recommended_badge"] = "{vramGb} GB ({consoleProfile})",
                    ["crash.device_removed"] = "Device removed {exitCode}"
                })
        ]);

        PlayViewModel playVm = new(
            hwDetector,
            new SmartPresetEngine(),
            runner,
            Substitute.For<ILarpRuntimeManager>(),
            Substitute.For<ILarpUpdateService>(),
            Substitute.For<ISelfUpdateService>(),
            new CrashAdvisor(),
            localization,
            state);
        DiagnosticsViewModel diagVm = new(state, Substitute.For<ILogBundler>(), localization, paths);

        await playVm.RefreshHardwareAsync();
        playVm.GameExecutablePath = @"D:\Game\game.exe";
        playVm.ApplyRecommendedSettings();

        Assert.True(playVm.CanLaunch);
        Assert.Equal(ConsoleProfile.SeriesX, state.Profile.Console);

        await playVm.LaunchAsync();

        Assert.True(diagVm.HasLastAdvice);
        Assert.Equal("Device removed -2005270523", diagVm.LastAdviceText);

        state.UpdateProfile(state.Profile with { NoMods = true, WaveWidth = ShaderWaveWidth.Lanes32 });
        diagVm.ResetDefaults();
        Assert.False(state.Profile.NoMods);
        Assert.Equal(ShaderWaveWidth.Default, state.Profile.WaveWidth);
    }

    [Fact]
    public async Task UpdatesViewModel_CheckAndSelectRelease_DetectsShaderRecompileAndWaveReset()
    {
        LarpReleaseInfo release = new(
            "amd-4.6",
            "4.6",
            DateTimeOffset.UtcNow,
            "**Shader recompile: yes**\nIf you had set `wave_lanes = 32`, set it back to `default`.",
            []);

        ILarpUpdateService larpUpdater = Substitute.For<ILarpUpdateService>();
        larpUpdater.FetchReleasesAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Success([release]));

        ILarpRuntimeManager runtimeManager = Substitute.For<ILarpRuntimeManager>();
        runtimeManager.GetInstalledTagsAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<string>>.Success(["amd-4.6", "amd-4.5"]));
        runtimeManager.GetActiveTagAsync(Arg.Any<CancellationToken>())
            .Returns(Result<string?>.Success("amd-4.6"));

        ISelfUpdateService selfUpdater = Substitute.For<ISelfUpdateService>();
        selfUpdater.CheckForUpdateAsync(Arg.Any<Version>(), Arg.Any<CancellationToken>())
            .Returns(Result<LarpReleaseInfo?>.Success(null));

        LocalizationResolver localization = new();
        WorkspacePaths paths = new(_tempDir, _tempDir);
        LauncherStateStore state = new(Substitute.For<IConfigSerializer>(), Substitute.For<IUserSettingsStore>(), paths);

        UpdatesViewModel vm = new(larpUpdater, runtimeManager, selfUpdater, localization, state);
        await vm.RefreshLocalStateAsync();
        await vm.CheckForUpdatesAsync();

        Assert.Equal("amd-4.6", state.ActiveRuntimeTag);
        Assert.True(vm.RequiresShaderRecompile);
        Assert.True(vm.SuggestsWaveLanesReset);
        Assert.Equal(2, vm.InstalledTags.Count);
    }

    [Fact]
    public async Task PlayViewModel_CarouselAndImportLocalLarp_NavigatesSlidesAndHydratesOptions()
    {
        string extRoot = Path.Combine(_tempDir, "larp-amd-fix-4.2");
        Directory.CreateDirectory(Path.Combine(extRoot, "bin"));
        Directory.CreateDirectory(Path.Combine(extRoot, "data"));
        await File.WriteAllTextAsync(Path.Combine(extRoot, "bin", "larp.exe"), "stub");
        await File.WriteAllTextAsync(Path.Combine(extRoot, "BUILD.txt"), "amd-4.6");
        await File.WriteAllTextAsync(Path.Combine(extRoot, "game-dir.txt"), @"D:\Local\Game");
        await File.WriteAllTextAsync(Path.Combine(extRoot, "launcher.ini"), "s");
        await File.WriteAllTextAsync(Path.Combine(extRoot, "options.ini"), "stream_budget = 3072\n");

        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        using ServiceProvider provider = global::LL.App.App.BuildServiceProvider(paths);
        PlayViewModel playVm = provider.GetRequiredService<PlayViewModel>();
        LauncherStateStore state = provider.GetRequiredService<LauncherStateStore>();

        Assert.Equal(6, playVm.CarouselSlides.Count);
        Assert.Equal(0, playVm.ActiveSlideIndex);
        playVm.NextSlide();
        Assert.Equal(1, playVm.ActiveSlideIndex);
        playVm.PreviousSlide();
        Assert.Equal(0, playVm.ActiveSlideIndex);

        await playVm.AddCustomTitleSlideAsync("My Title", @"D:\Local\Game\game.exe");
        Assert.Equal(7, playVm.CarouselSlides.Count);
        Assert.Equal("My Title", playVm.ActiveSlide?.Title);

        playVm.LocalInstallationPathInput = extRoot;
        await playVm.ImportLocalInstallationAsync();

        Assert.NotNull(state.ActiveInstallation);
        Assert.Equal("larp-amd-fix-4.2", state.ActiveInstallation.DisplayName);
        Assert.Equal(ConsoleProfile.SeriesS, state.Profile.Console);
        Assert.Equal(3072, state.Profile.StreamBudgetMb);
    }

    [AvaloniaFact]
    public async Task HomeCarouselAndSidebarAndNotificationsAndAutoFetch_BehaveAsSpecified()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        WorkspacePaths paths = new(repoRoot, Path.Combine(_tempDir, "ws"));
        ServiceCollection services = new();
        LL.Infrastructure.DependencyInjection.ServiceCollectionExtensions.AddLlServices(services, paths);

        LarpReleaseInfo fakeRelease = new(
            "v2026.12.06-amd-4.6",
            "amd-4.6",
            DateTimeOffset.UtcNow,
            "**Shader recompile: yes**\n### Fixes\n- Fixed `wave_lanes = 32`.",
            []);

        ILarpUpdateService updater = Substitute.For<ILarpUpdateService>();
        updater.FetchReleasesAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Success([fakeRelease]));
        updater.InstallReleaseAsync(Arg.Any<LarpReleaseInfo>(), Arg.Any<IProgress<double>?>(), Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success(Path.Combine(paths.RuntimesDirectory, "v2026.12.06-amd-4.6")));

        ILarpRuntimeManager runtimeManager = Substitute.For<ILarpRuntimeManager>();
        int listCalls = 0;
        runtimeManager.GetInstallationsAsync(Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                listCalls++;
                IReadOnlyList<LocalLarpInstallation> list = listCalls > 1
                    ? [new LocalLarpInstallation("v2026.12.06-amd-4.6", "v2026.12.06-amd-4.6", paths.WorkspaceDirectory, "larp.exe", paths.DataDirectory, Path.Combine(paths.DataDirectory, "options.ini"), true)]
                    : [];
                return Task.FromResult(Result<IReadOnlyList<LocalLarpInstallation>>.Success(list));
            });
        runtimeManager.GetInstalledTagsAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<string>>.Success(["v2026.12.06-amd-4.6"]));
        runtimeManager.GetActiveTagAsync(Arg.Any<CancellationToken>())
            .Returns(Result<string?>.Success("v2026.12.06-amd-4.6"));

        ISelfUpdateService selfUpdater = Substitute.For<ISelfUpdateService>();
        selfUpdater.CheckForUpdateAsync(Arg.Any<Version>(), Arg.Any<CancellationToken>())
            .Returns(Result<LarpReleaseInfo?>.Success(null));

        services.AddSingleton(updater);
        services.AddSingleton(selfUpdater);
        services.AddSingleton(runtimeManager);
        services.AddSingleton<LauncherStateStore>();
        services.AddSingleton<PlayViewModel>();
        services.AddSingleton<GraphicsViewModel>();
        services.AddSingleton<ControlsViewModel>();
        services.AddSingleton<UpdatesViewModel>();
        services.AddSingleton<DiagnosticsViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<MainWindowViewModel>();

        using ServiceProvider provider = services.BuildServiceProvider();
        MainWindowViewModel mainVm = provider.GetRequiredService<MainWindowViewModel>();
        await mainVm.Settings.ReloadLocalesAsync();
        await mainVm.Play.RefreshInstallationsAsync();
        Assert.Empty(mainVm.Play.Installations);

        // 6 default carousel slides
        Assert.Equal(6, mainVm.Play.CarouselSlides.Count);
        Assert.Contains("0.1.0", mainVm.AppVersionTag, StringComparison.Ordinal);

        // Collapsible sidebar toggles & persists
        Assert.False(mainVm.IsSidebarCollapsed);
        mainVm.ToggleSidebar();
        Assert.True(mainVm.IsSidebarCollapsed);
        Assert.Equal(86.0, mainVm.SidebarWidth);

        // Collapsible Home alert/release groups
        mainVm.Play.ToggleNotificationsExpanded();
        Assert.False(mainVm.Play.IsNotificationsExpanded);
        mainVm.Play.ToggleReleasesExpanded();
        Assert.False(mainVm.Play.IsReleasesExpanded);

        // Clicking a notification navigates directly and closes drawer
        mainVm.ToggleNotifications();
        Assert.True(mainVm.IsNotificationsOpen);
        mainVm.ClickNotification(new HomeNotificationItem("Update", PreflightSeverity.Info, LauncherSection.Updates));
        Assert.False(mainVm.IsNotificationsOpen);
        Assert.Equal(LauncherSection.Updates, mainVm.ActiveSection);

        // Auto-fetch updates triggers when navigating to Updates
        await Task.Delay(60);
        Dispatcher.UIThread.RunJobs();
        await updater.Received(1).FetchReleasesAsync(Arg.Any<CancellationToken>());
        Assert.NotEmpty(mainVm.Updates.ChangelogBlocks);

        // Installing a release notifies PlayViewModel to refresh Installations automatically
        await mainVm.Updates.InstallSelectedReleaseAsync();
        await Task.Delay(60);
        Dispatcher.UIThread.RunJobs();
        Assert.Single(mainVm.Play.Installations);
    }

    [Fact]
    public async Task UserSettingsStore_SaveAndRestore_PersistsThemeLocaleAndProfileAcrossSessions()
    {
        string appDir = Path.Combine(_tempDir, "app");
        string wsDir = Path.Combine(_tempDir, "ws");
        WorkspacePaths paths = new(appDir, wsDir);

        using (ServiceProvider sp1 = global::LL.App.App.BuildServiceProvider(paths))
        {
            MainWindowViewModel main1 = sp1.GetRequiredService<MainWindowViewModel>();
            main1.ToggleTheme(); // Dark -> Light
            main1.Play.GameExecutablePath = @"D:\MyGame\title.exe";
            LauncherStateStore store1 = sp1.GetRequiredService<LauncherStateStore>();
            store1.UpdateProfile(store1.Profile with { Console = ConsoleProfile.SeriesS });
            Result saved = await store1.SaveUserSettingsAsync();
            Assert.True(saved.IsSuccess);
        }

        using (ServiceProvider sp2 = global::LL.App.App.BuildServiceProvider(paths))
        {
            LauncherStateStore store2 = sp2.GetRequiredService<LauncherStateStore>();
            await store2.LoadUserSettingsAsync();

            Assert.Equal(ThemeModePreference.Light, store2.ThemePreference);
            Assert.Equal(@"D:\MyGame\title.exe", store2.GameExecutablePath);
            Assert.Equal(ConsoleProfile.SeriesS, store2.Profile.Console);
        }
    }

    [Fact]
    public void ViewsAndPtBrCatalog_EveryTrKeyExistsAndZeroHardcodedHexColorsExistInViews()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string viewsDir = Path.Combine(repoRoot, "src", "LL.App", "Views");
        string ptBrPath = Path.Combine(repoRoot, "locales", "pt-BR.json");

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(ptBrPath));
        HashSet<string> definedKeys = doc.RootElement.EnumerateObject().Select(static p => p.Name).ToHashSet(StringComparer.Ordinal);

        string[] axamlFiles = Directory.GetFiles(viewsDir, "*.axaml", SearchOption.AllDirectories);
        Assert.NotEmpty(axamlFiles);

        foreach (string file in axamlFiles)
        {
            string content = File.ReadAllText(file);

            // Enforce Design System invariant: zero hardcoded hex colors in Views.
            Assert.DoesNotMatch(HexColorRegex(), content);

            // Enforce i18n invariant: every {loc:Tr ...} key must exist in baseline pt-BR.json.
            foreach (Match match in TrKeyRegex().Matches(content))
            {
                string key = match.Groups["key"].Value;
                Assert.True(definedKeys.Contains(key), $"Key '{key}' referenced in '{Path.GetFileName(file)}' is missing from locales/pt-BR.json.");
            }
        }
    }

    [Fact]
    public void PlatformIconsAndPackagingFiles_ExistWithValidHeaders()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string assetsDir = Path.Combine(repoRoot, "src", "LL.App", "Assets");
        string packagingDir = Path.Combine(repoRoot, "src", "LL.App", "Packaging");

        byte[] icoBytes = File.ReadAllBytes(Path.Combine(assetsDir, "ll-icon.ico"));
        Assert.True(icoBytes.Length > 22);
        Assert.Equal([0x00, 0x00, 0x01, 0x00, 0x06, 0x00], icoBytes[..6]);

        byte[] icnsBytes = File.ReadAllBytes(Path.Combine(assetsDir, "ll-icon.icns"));
        Assert.True(icnsBytes.Length > 16);
        Assert.Equal("icns"u8.ToArray(), icnsBytes[..4]);

        byte[] pngBytes = File.ReadAllBytes(Path.Combine(assetsDir, "ll-icon.png"));
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], pngBytes[..4]);

        byte[] png512Bytes = File.ReadAllBytes(Path.Combine(assetsDir, "ll-icon-512.png"));
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], png512Bytes[..4]);

        string plist = File.ReadAllText(Path.Combine(packagingDir, "macos", "Info.plist"));
        Assert.Contains("ll-icon.icns", plist, StringComparison.Ordinal);

        string desktop = File.ReadAllText(Path.Combine(packagingDir, "linux", "ll.desktop"));
        Assert.Contains("Icon=ll-launcher", desktop, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"#[0-9A-Fa-f]{6,8}\b", RegexOptions.CultureInvariant)]
    private static partial Regex HexColorRegex();

    [GeneratedRegex(@"\{loc:Tr\s+(?<key>[a-zA-Z0-9_.-]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex TrKeyRegex();
}
