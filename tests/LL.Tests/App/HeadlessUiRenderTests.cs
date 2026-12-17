using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using LL.App.Localization;
using LL.App.Services;
using LL.App.ViewModels;
using LL.App.Views;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Hardware;
using LL.Core.Localization;
using LL.Core.Updates;
using LL.Infrastructure.System;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(LL.Tests.Ui.HeadlessTestAppBuilder))]

namespace LL.Tests.Ui;

public static class HeadlessTestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<global::LL.App.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                UseHeadlessDrawing = false
            });
}

[Collection("UiGlobals")]
public sealed class HeadlessUiRenderTests
{
    [AvaloniaFact]
    public async Task RenderMainWindow_DarkAndLightThemes_RendersCleanlyWithoutClipping()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string tempWs = Path.Combine(Path.GetTempPath(), $"ll-ui-render-{Guid.NewGuid():N}");
        try
        {
            WorkspacePaths paths = new(repoRoot, tempWs);
            ServiceCollection services = new();
            LL.Infrastructure.DependencyInjection.ServiceCollectionExtensions.AddLlServices(services, paths);

            IRuntimeCatalogSyncService fakeCatalogSync = Substitute.For<IRuntimeCatalogSyncService>();
            fakeCatalogSync.SyncAsync(Arg.Any<CancellationToken>())
                .Returns(Result<RuntimeCatalogSyncOutcome>.Success(new RuntimeCatalogSyncOutcome(0, 0, [])));
            services.AddSingleton(fakeCatalogSync);

            // Replace network release client with deterministic offline release stub for visual verification
            ILarpUpdateService fakeUpdater = Substitute.For<ILarpUpdateService>();
            IReadOnlyList<LarpReleaseInfo> fakeReleases =
                [
                    new LarpReleaseInfo(
                        "v2026.12.06-amd-4.6",
                        "amd-4.6: RX 9000 shader crash fixed, ultrawide monitors",
                        DateTimeOffset.UtcNow,
                        "**Shader recompile: yes**\n## Changelog\n### Crashes\n- **RX 9000** crash while building shaders fixed (`amdxc64.dll`).\n- Slow after respawn fixed ([#348](https://github.com/iceboerg00/larp-amd/issues/348)).\n### Display\n- *Ultrawide* monitors now keep the correct aspect ratio.",
                        [
                            new ReleaseAssetInfo("larp-amd-4.6.zip", 48L * 1024 * 1024, "https://example.invalid/larp-amd-4.6.zip", "sha256:" + new string('a', 64)),
                            // Same stub answers every runtime: the wizard's AMD recommendation is LarpCity windows-amd.
                            new ReleaseAssetInfo("larp-v4.6-windows-amd-FULL.zip", 900L * 1024 * 1024, "https://example.invalid/larp-v4.6-windows-amd-FULL.zip", "sha256:" + new string('b', 64))
                        ])
                ];
            fakeUpdater.FetchReleasesAsync(Arg.Any<CancellationToken>())
                .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Success(fakeReleases));
            fakeUpdater.FetchReleasesAsync(Arg.Any<LL.Core.Runtimes.RuntimeManifest>(), Arg.Any<CancellationToken>())
                .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Success(fakeReleases));
            services.AddSingleton(fakeUpdater);

            ISelfUpdateService fakeSelf = Substitute.For<ISelfUpdateService>();
            fakeSelf.CheckForUpdateAsync(Arg.Any<Version>(), Arg.Any<CancellationToken>())
                .Returns(Result<LarpReleaseInfo?>.Success(null));
            services.AddSingleton(fakeSelf);
            services.AddSingleton(Substitute.For<IAppShutdown>());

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

            using ServiceProvider provider = services.BuildServiceProvider();

            ILocalizationService loc = provider.GetRequiredService<ILocalizationService>();
            ILocaleLoader loader = provider.GetRequiredService<ILocaleLoader>();
            Result<IReadOnlyList<LocaleCatalog>> loaded = await loader.LoadAllAsync();
            if (loaded.IsSuccess)
            {
                loc.LoadCatalogs(loaded.Value);
            }
            Loc.SetCurrent(loc);

            MainWindowViewModel mainVm = provider.GetRequiredService<MainWindowViewModel>();
            LauncherStateStore state = provider.GetRequiredService<LauncherStateStore>();
            state.UpdateHardware(new HardwareProfile(
                HostOs.Windows,
                "AMD Ryzen 7 5800X3D",
                16,
                32_768,
                16_384,
                "AMD Radeon RX 7800 XT",
                GpuVendor.Amd,
                GpuArchitecture.AmdRdna3,
                16_384,
                "24.12.1",
                "0x747E",
                true));
            mainVm.Play.GameExecutablePath = @"A:\GTA6.Xbox.v1.0.2.1-CYBERLEEK\game.exe";

            // One managed runtime, one local folder, and one local folder that vanished before startup
            string managedExeDir = Path.Combine(paths.GetRuntimeDirectory("amd-4.6.1"), "bin");
            Directory.CreateDirectory(managedExeDir);
            await File.WriteAllTextAsync(Path.Combine(managedExeDir, "larp.exe"), "stub");
            // The runtime's own options page: a cut of larp-amd 4.7's file, or a whole one given for a visual check.
            string optionsSample = Environment.GetEnvironmentVariable("LL_UI_RUNTIME_OPTIONS_FILE") is { Length: > 0 } sample && File.Exists(sample)
                ? await File.ReadAllTextAsync(sample)
                : LL.Tests.Runtimes.RuntimeOptionsTests.Manifest;
            await File.WriteAllTextAsync(Path.Combine(managedExeDir, LL.Core.Runtimes.RuntimeOptionsManifest.FileName), optionsSample);
            ILarpRuntimeManager runtimeManager = provider.GetRequiredService<ILarpRuntimeManager>();
            foreach (string folder in new[] { "larp-amd-fix-4.2", "larp-old-gone" })
            {
                string binDir = Path.Combine(tempWs, "external", folder, "bin");
                Directory.CreateDirectory(Path.Combine(binDir, "shader-replace"));
                await File.WriteAllTextAsync(Path.Combine(binDir, "larp.exe"), "stub");
                await File.WriteAllTextAsync(Path.Combine(tempWs, "external", folder, "BUILD.txt"), "larp.exe tag amd-4.6");
                Assert.True((await runtimeManager.RegisterExternalInstallationAsync(Path.GetDirectoryName(binDir)!)).IsSuccess);
            }
            Directory.Delete(Path.Combine(tempWs, "external", "larp-old-gone"), recursive: true);
            Assert.True((await runtimeManager.ActivateTagAsync("amd-4.6.1")).IsSuccess);

            await mainVm.Play.VerifyInstallationsAsync();
            await mainVm.Play.RefreshInstallationsAsync();
            await mainVm.Updates.RefreshLocalStateAsync(); // startup does this in MainWindowViewModel.InitializeAsync
            Assert.Equal(2, mainVm.Play.Installations.Count);
            Assert.Contains(mainVm.Play.Installations, static i => i.IsManaged);
            Assert.Contains(mainVm.Play.Installations, static i => !i.IsManaged);
            await mainVm.Play.RefreshHomeFeedAsync();
            Assert.Contains(mainVm.Play.Notifications, static n => n.Message.Contains("larp-old-gone", StringComparison.Ordinal));
            Assert.DoesNotContain("[missing:", mainVm.Play.StatusMessage, StringComparison.Ordinal);

            if (Application.Current is not null)
            {
                Application.Current.RequestedThemeVariant = ThemeVariant.Dark;
            }

            MainWindow window = new()
            {
                DataContext = mainVm
            };
            window.Show();
            PumpFrames();

            string scratchDir = Environment.GetEnvironmentVariable("LL_UI_SCREENSHOT_DIR") ?? Path.Combine(tempWs, "frames");
            Directory.CreateDirectory(scratchDir);

            using (Bitmap? darkFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(darkFrame);
                darkFrame.Save(Path.Combine(scratchDir, "fixed_dark.png"));
            }

            // Play hero: the title, its runtime, and the newer runtime version as one notice (no feed, no repeated alerts)
            Assert.False(string.IsNullOrWhiteSpace(mainVm.Play.GameTitle));
            Assert.Contains("amd-4.6.1", mainVm.Play.HeroRuntimeText, StringComparison.Ordinal);
            Assert.True(mainVm.Play.HasUpdateAvailable);
            Assert.False(mainVm.Play.HasStatus);

            Avalonia.Controls.ScrollViewer? sv = Avalonia.VisualTree.VisualExtensions.FindDescendantOfType<Avalonia.Controls.ScrollViewer>(window);
            Assert.NotNull(sv);
            sv.ScrollToEnd();
            PumpFrames();
            using (Bitmap? homeBottomFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(homeBottomFrame);
                homeBottomFrame.Save(Path.Combine(scratchDir, "v3_home_bottom_expanded.png"));
            }

            mainVm.Play.ToggleAdvancedExpanded();
            PumpFrames();
            sv.ScrollToEnd();
            PumpFrames();
            using (Bitmap? homeCollapsedFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(homeCollapsedFrame);
                homeCollapsedFrame.Save(Path.Combine(scratchDir, "v3_home_bottom_collapsed.png"));
            }

            mainVm.Play.ToggleAdvancedExpanded();

            // Installation picker dropdown with origin badges
            Avalonia.Controls.ComboBox? installCombo = Avalonia.VisualTree.VisualExtensions
                .GetVisualDescendants(window)
                .OfType<Avalonia.Controls.ComboBox>()
                .FirstOrDefault(static c => c.ItemsSource is System.Collections.ObjectModel.ObservableCollection<InstallationChoice>);
            Assert.NotNull(installCombo);
            sv.Offset = new Vector(0, 300);
            installCombo.IsDropDownOpen = true;
            PumpFrames();
            using (Bitmap? comboFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(comboFrame);
                comboFrame.Save(Path.Combine(scratchDir, "v4_install_origin_badges.png"));
            }
            installCombo.IsDropDownOpen = false;

            // CLI preview card with its copy button
            sv.ScrollToEnd();
            PumpFrames();
            using (Bitmap? cliFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(cliFrame);
                cliFrame.Save(Path.Combine(scratchDir, "v5_cli_copy.png"));
            }

            // Running session: green "Em execução" tag with PID + expanded larp output box
            mainVm.Play.ProcessIdText = "PID 18244";
            mainVm.Play.ProcessId = 18244;
            mainVm.Play.IsLaunching = true;
            mainVm.Play.IsProcessRunning = true;
            Assert.True(mainVm.Play.CanStopGame);
            foreach (string line in new[]
            {
                "\u001b[2m2026-12-08T01:57:38Z\u001b[0m \u001b[32m INFO\u001b[0m larp: larp.exe tag amd-4.6 (series-x)",
                "2026-12-08T01:57:38Z  INFO larp::shader: preloading 18342 pipelines with 16 threads",
                "2026-12-08T01:57:41Z  WARN larp::d3d12: DRED enabled (gpu_debug = on)",
                "2026-12-08T01:57:44Z  INFO larp::title: game_scarlett_master.exe started"
            })
            {
                mainVm.Play.AppendProcessOutput(line);
            }
            mainVm.Play.IsOutputExpanded = true;
            sv.ScrollToHome();
            PumpFrames();
            using (Bitmap? runningTopFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(runningTopFrame);
                runningTopFrame.Save(Path.Combine(scratchDir, "v6_running_hero.png"));
            }
            sv.Offset = new Vector(0, 420);
            PumpFrames();
            using (Bitmap? runningFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(runningFrame);
                runningFrame.Save(Path.Combine(scratchDir, "v6_running_output.png"));
            }
            mainVm.Play.IsProcessRunning = false;
            mainVm.Play.IsLaunching = false;
            Assert.True(mainVm.Play.CanLaunch);
            mainVm.Play.ClearProcessOutput();
            mainVm.Play.IsOutputExpanded = false;
            sv.ScrollToEnd();
            PumpFrames();

            // Save backups card: one manual backup listed, then the restore confirmation
            string saveFile = Path.Combine(paths.DataDirectory, "7952987A", "saves", "0009000000000001");
            Directory.CreateDirectory(Path.GetDirectoryName(saveFile)!);
            await File.WriteAllTextAsync(saveFile, "slot");
            await File.WriteAllTextAsync(Path.Combine(paths.DataDirectory, "7952987A", "settings.ini"), "x=1");
            SaveBackupsViewModel saves = mainVm.Play.Saves;
            await saves.CreateBackupAsync();
            Assert.True(saves.HasBackups);
            saves.IsExpanded = true;
            sv.Offset = new Vector(0, 420);
            PumpFrames();
            using (Bitmap? savesFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(savesFrame);
                savesFrame.Save(Path.Combine(scratchDir, "v8_saves_card.png"));
            }

            saves.RequestRestore(saves.Backups[0]);
            Assert.True(saves.IsConfirmDialogOpen);
            PumpFrames();
            using (Bitmap? restoreFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(restoreFrame);
                restoreFrame.Save(Path.Combine(scratchDir, "v8_restore_dialog.png"));
            }
            saves.CancelConfirm();
            saves.IsExpanded = false;

            // Unknown-source title executable: red SHA-256 banner, then the trust dialog on launch
            string fakeGameDir = Path.Combine(tempWs, "game");
            Directory.CreateDirectory(fakeGameDir);
            await File.WriteAllTextAsync(Path.Combine(fakeGameDir, LL.Core.Configuration.LarpConfigMapper.TitleExecutableName), "not the authentic title");
            string originalGamePath = mainVm.Play.GameExecutablePath;
            mainVm.Play.GameExecutablePath = fakeGameDir;
            await mainVm.Play.CheckTitleIntegrityAsync();
            Assert.True(mainVm.Play.IsTitleUnknownSource);
            sv.Offset = new Vector(0, 520);
            PumpFrames();
            using (Bitmap? unknownFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(unknownFrame);
                unknownFrame.Save(Path.Combine(scratchDir, "v7_title_unknown_source.png"));
            }

            await mainVm.Play.LaunchAsync();
            Assert.True(mainVm.Play.IsTrustDialogOpen);
            PumpFrames();
            using (Bitmap? trustFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(trustFrame);
                trustFrame.Save(Path.Combine(scratchDir, "v7_trust_dialog.png"));
            }
            mainVm.Play.CancelTrust();
            mainVm.Play.GameExecutablePath = originalGamePath;
            sv.ScrollToEnd();
            PumpFrames();

            // "Falta pouco": without a title executable the hero names what is missing and Play stays off
            mainVm.Play.GameExecutablePath = string.Empty;
            PumpFrames();
            Assert.Equal(PlayBlocker.Title, mainVm.Play.Blocker);
            Assert.True(mainVm.Play.IsNotReady);
            Assert.False(mainVm.Play.CanLaunch);
            sv.ScrollToHome();
            PumpFrames();
            using (Bitmap? blockedFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(blockedFrame);
                blockedFrame.Save(Path.Combine(scratchDir, "v13_play_blocked.png"));
            }

            mainVm.Play.GameExecutablePath = originalGamePath;
            PumpFrames();
            Assert.Equal(PlayBlocker.None, mainVm.Play.Blocker);
            sv.ScrollToEnd();
            PumpFrames();

            // Delete-installation confirmation dialog (asks about data\)
            Assert.NotNull(mainVm.Play.SelectedInstallation);
            mainVm.Play.RequestDeleteInstallation();
            Assert.True(mainVm.Play.IsDeleteDialogOpen);
            PumpFrames();
            using (Bitmap? deleteFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(deleteFrame);
                deleteFrame.Save(Path.Combine(scratchDir, "v5_delete_modal.png"));
            }
            mainVm.Play.CancelDeleteInstallation();
            Assert.False(mainVm.Play.IsDeleteDialogOpen);

            // First-run wizard: game folder → larp release (latest suggested) → recommended settings
            FirstRunWizardViewModel wizard = mainVm.Wizard;
            wizard.Open();
            wizard.GameFolderPath = fakeGameDir;
            Assert.True(wizard.IsGameFolderValid);
            PumpFrames();
            using (Bitmap? wizardGameFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(wizardGameFrame);
                wizardGameFrame.Save(Path.Combine(scratchDir, "v9_wizard_game.png"));
            }

            await wizard.ConfirmGameFolderAsync();
            Assert.True(wizard.IsLarpStep);
            Assert.True(wizard.SelectedRelease?.IsRecommended);
            PumpFrames();
            using (Bitmap? wizardLarpFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(wizardLarpFrame);
                wizardLarpFrame.Save(Path.Combine(scratchDir, "v9_wizard_larp.png"));
            }

            await wizard.SkipStepAsync();
            Assert.True(wizard.IsSettingsStep);
            Assert.True(wizard.HasRecommendation);
            Assert.DoesNotContain(wizard.RecommendedRows, static r => r.Label.Contains("[missing:", StringComparison.Ordinal));
            PumpFrames();
            using (Bitmap? wizardSettingsFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(wizardSettingsFrame);
                wizardSettingsFrame.Save(Path.Combine(scratchDir, "v9_wizard_settings.png"));
            }

            wizard.Close();
            Assert.False(wizard.IsOpen);
            mainVm.Play.GameExecutablePath = originalGamePath;
            PumpFrames();

            sv.ScrollToHome();
            PumpFrames();

            PlayView? pv = Avalonia.VisualTree.VisualExtensions.FindDescendantOfType<PlayView>(window);
            Assert.NotNull(pv);
            if (pv.Content is Avalonia.Controls.StackPanel sp)
            {
                Assert.True(sp.Bounds.Width <= pv.Bounds.Width + 0.5, $"StackPanel overflowed PlayView: {sp.Bounds.Width} > {pv.Bounds.Width}");
                foreach (Avalonia.Controls.Control child in sp.Children)
                {
                    Assert.True(child.Bounds.Width <= pv.Bounds.Width + 0.5, $"Child {child.GetType().Name} overflowed PlayView: {child.Bounds.Width} > {pv.Bounds.Width}");
                }
            }

            mainVm.ToggleTheme();
            PumpFrames();

            using (Bitmap? lightFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(lightFrame);
                lightFrame.Save(Path.Combine(scratchDir, "fixed_light.png"));
            }

            // Verify collapsed sidebar + open notifications drawer renders cleanly
            mainVm.ToggleTheme(); // back to Dark
            mainVm.ToggleSidebar();
            mainVm.ToggleNotifications();
            PumpFrames();
            using (Bitmap? drawerFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(drawerFrame);
                drawerFrame.Save(Path.Combine(scratchDir, "v2_drawer_collapsed.png"));
            }

            // Switch to Updates view and verify rendered Markdown blocks (without raw markdown tokens)
            mainVm.ToggleSidebar();
            await mainVm.Updates.RefreshLocalStateAsync();
            mainVm.Updates.SelectedRuntime = mainVm.Updates.RuntimeOptions.Single(static o => o.Manifest.Id == LL.Core.Runtimes.RuntimeIds.LarpCity);
            mainVm.NavigateTo(LauncherSection.Updates);
            PumpFrames();
            Assert.NotEmpty(mainVm.Updates.ChangelogBlocks);
            using (Bitmap? updatesFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(updatesFrame);
                updatesFrame.Save(Path.Combine(scratchDir, "v2_updates.png"));
            }

            mainVm.NavigateTo(LauncherSection.Settings);
            PumpFrames();
            using (Bitmap? settingsFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(settingsFrame);
                settingsFrame.Save(Path.Combine(scratchDir, "v17_settings_top.png"));
            }

            mainVm.NavigateTo(LauncherSection.RuntimeOptions);
            await mainVm.RuntimeOptions.ActivateAsync();
            PumpFrames();
            Assert.True(mainVm.RuntimeOptions.HasManifest);
            using (Bitmap? optionsFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(optionsFrame);
                optionsFrame.Save(Path.Combine(scratchDir, "v18_runtime_options.png"));
            }

            mainVm.RuntimeOptions.SelectTabCommand.Execute(mainVm.RuntimeOptions.Tabs[^1]);
            PumpFrames();
            using (Bitmap? maintenanceFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(maintenanceFrame);
                maintenanceFrame.Save(Path.Combine(scratchDir, "v18_runtime_options_last_tab.png"));
            }

            mainVm.RuntimeOptions.SearchText = "shadow";
            PumpFrames();
            using (Bitmap? searchFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(searchFrame);
                searchFrame.Save(Path.Combine(scratchDir, "v18_runtime_options_search.png"));
            }

            mainVm.RuntimeOptions.SearchText = string.Empty;
            mainVm.NavigateTo(LauncherSection.Settings);
            PumpFrames();

            Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            PumpFrames();
            using (Bitmap? settingsLightFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(settingsLightFrame);
                settingsLightFrame.Save(Path.Combine(scratchDir, "v17_settings_light.png"));
            }

            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            PumpFrames();

            // M4: runtime catalog card (every bundled runtime, no skipped files)
            Assert.Equal(6, mainVm.Settings.CatalogRuntimes.Count);
            Assert.False(mainVm.Settings.HasCatalogIssues);
            sv.ScrollToEnd();
            PumpFrames();
            using (Bitmap? catalogFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(catalogFrame);
                catalogFrame.Save(Path.Combine(scratchDir, "v11_settings_catalog.png"));
            }

            // M4: Updates for LarpCity — runtime, channel ("Automático" = windows-amd on this AMD machine), RC and package card
            mainVm.NavigateTo(LauncherSection.Updates);
            mainVm.Updates.SelectedRuntime = mainVm.Updates.RuntimeOptions.Single(static o => o.Manifest.Id == LL.Core.Runtimes.RuntimeIds.LarpCity);
            await mainVm.Updates.CheckForUpdatesAsync();
            PumpFrames();
            Assert.True(mainVm.Updates.HasChannelChoice);
            Assert.Equal("windows-amd", mainVm.Updates.EffectiveChannel?.Id);
            Assert.Contains("windows-amd-FULL.zip", mainVm.Updates.PackageText, StringComparison.Ordinal);
            Assert.Equal(2, mainVm.Updates.InstalledInstallations.Count);
            Assert.NotNull(mainVm.Updates.SelectedInstalled);
            using (Bitmap? cityUpdatesFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(cityUpdatesFrame);
                cityUpdatesFrame.Save(Path.Combine(scratchDir, "v11_updates_larpcity.png"));
            }

            // Redesigned Updates: installed list with exactly one "in use" row, release list tags, one adaptive action
            Assert.Equal(2, mainVm.Updates.InstalledRows.Count);
            Assert.Single(mainVm.Updates.InstalledRows, static r => r.IsActive);
            Assert.NotEmpty(mainVm.Updates.ReleaseItems);
            Assert.True(mainVm.Updates.ReleaseItems[0].IsLatest);
            Assert.Same(mainVm.Updates.SelectedRelease, mainVm.Updates.SelectedReleaseItem?.Release);
            Assert.True(mainVm.Updates.CanInstallSelected);
            Assert.False(mainVm.Updates.HasActionStatus);
            sv.ScrollToHome();
            foreach ((ThemeVariant theme, string name) in new[] { (ThemeVariant.Dark, "v12_updates_top_dark.png"), (ThemeVariant.Light, "v12_updates_top_light.png") })
            {
                Application.Current!.RequestedThemeVariant = theme;
                PumpFrames();
                using Bitmap? topFrame = window.CaptureRenderedFrame();
                Assert.NotNull(topFrame);
                topFrame.Save(Path.Combine(scratchDir, name));
            }

            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            PumpFrames();

            // Runtime marked "down": true (MiniXS) shows the DOWN tag and error banner cleanly
            RuntimeChoice? miniXsChoice = mainVm.Updates.RuntimeOptions.FirstOrDefault(static o => o.Manifest.Id == LL.Core.Runtimes.RuntimeIds.MiniXS);
            if (miniXsChoice is not null)
            {
                mainVm.Updates.SelectedRuntime = miniXsChoice;
                await mainVm.Updates.CheckForUpdatesAsync();
                PumpFrames();
                Assert.True(mainVm.Updates.IsSelectedRuntimeDown);
                using Bitmap? downUpdatesFrame = window.CaptureRenderedFrame();
                Assert.NotNull(downUpdatesFrame);
                downUpdatesFrame.Save(Path.Combine(scratchDir, "v12_updates_down.png"));
            }

            mainVm.NavigateTo(LauncherSection.Graphics);
            PumpFrames();
            using (Bitmap? graphicsFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(graphicsFrame);
                graphicsFrame.Save(Path.Combine(scratchDir, "v11_graphics.png"));
            }

            // Graphics: settings rows grouped in cards; the bottom (memory, runtime extras) and the light theme
            sv.ScrollToEnd();
            PumpFrames();
            using (Bitmap? graphicsBottomFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(graphicsBottomFrame);
                graphicsBottomFrame.Save(Path.Combine(scratchDir, "v14_graphics_bottom.png"));
            }

            sv.ScrollToHome();
            Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            PumpFrames();
            using (Bitmap? graphicsLightFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(graphicsLightFrame);
                graphicsLightFrame.Save(Path.Combine(scratchDir, "v14_graphics_light.png"));
            }

            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            PumpFrames();

            // Diagnostics (larp-amd): crash advice with its fix buttons, one override changed, then light theme
            state.UpdateLastCrashAdvice(new LL.Core.Diagnostics.CrashAdvice(
                "amd_shader_compiler",
                "crash.amd_shader_compiler",
                new Dictionary<string, string> { ["exitCode"] = "0xC0000005" },
                LL.Core.Diagnostics.RecommendedFixAction.UpdateLarpOrSetWaveLanes32));
            mainVm.Diagnostics.NoMods = true;
            mainVm.NavigateTo(LauncherSection.Diagnostics);
            PumpFrames();
            Assert.True(mainVm.Diagnostics.ShowShaderOptions);
            Assert.True(mainVm.Diagnostics.CanUseWave32FromAdvice);
            Assert.Equal(1, mainVm.Diagnostics.ChangedOverrideCount);
            using (Bitmap? diagnosticsFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(diagnosticsFrame);
                diagnosticsFrame.Save(Path.Combine(scratchDir, "v16_diagnostics_advice.png"));
            }

            Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            PumpFrames();
            using (Bitmap? diagnosticsLightFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(diagnosticsLightFrame);
                diagnosticsLightFrame.Save(Path.Combine(scratchDir, "v16_diagnostics_light.png"));
            }

            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            mainVm.Diagnostics.DismissAdviceCommand.Execute(null);
            mainVm.Diagnostics.ResetDefaultsCommand.Execute(null);
            Assert.False(mainVm.Diagnostics.HasLastAdvice);
            Assert.False(mainVm.Diagnostics.HasOverrides);
            PumpFrames();

            // M5: Controls for LarpCity in pt-BR (verifies DualSense touchpad, haptics & trigger strength labels)
            string larpCityExeDir = Path.Combine(tempWs, "runtimes", LL.Core.Runtimes.RuntimeIds.LarpCity, "windows-amd", "v1.3.0", "bin");
            Directory.CreateDirectory(Path.Combine(larpCityExeDir, "shader-replace"));
            await File.WriteAllTextAsync(Path.Combine(larpCityExeDir, "larp.exe"), "stub");
            await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(larpCityExeDir)!, "FRAME-GENERATION.md"), "# LarpCity");
            await state.ApplyInstallationAsync(new LocalLarpInstallation(
                "larpcity/windows-amd/v1.3.0",
                "v1.3.0",
                Path.GetDirectoryName(larpCityExeDir)!,
                Path.Combine(larpCityExeDir, "larp.exe"),
                paths.DataDirectory,
                Path.Combine(paths.DataDirectory, "options.ini"),
                IsManaged: true,
                RuntimeId: LL.Core.Runtimes.RuntimeIds.LarpCity,
                ChannelId: "windows-amd"));
            mainVm.NavigateTo(LauncherSection.Controls);
            PumpFrames();
            Assert.True(mainVm.Controls.ShowDualSenseHaptics);
            Assert.DoesNotContain(mainVm.Controls.TriggerStrengthOptions, static o => o.Label.StartsWith("[missing:", StringComparison.Ordinal));
            using (Bitmap? controlsFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(controlsFrame);
                controlsFrame.Save(Path.Combine(scratchDir, "v11_controls_larpcity.png"));
            }

            // Controls: custom light-bar colour (hex box + swatch), scrolled to the DualSense card, then light theme
            mainVm.Controls.SelectedLightbarModeChoice = mainVm.Controls.LightbarModeOptions[2];
            mainVm.Controls.LightbarColorText = "FF2E7E";
            Assert.Equal("FF2E7E", state.Profile.DualSenseLightbar);
            Avalonia.Controls.ScrollViewer? controlsScroll = Avalonia.VisualTree.VisualExtensions.FindDescendantOfType<Avalonia.Controls.ScrollViewer>(window);
            mainVm.Controls.MouseSensitivity = 1.35;
            PumpFrames();
            controlsScroll?.ScrollToEnd();
            PumpFrames();
            using (Bitmap? controlsBottomFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(controlsBottomFrame);
                controlsBottomFrame.Save(Path.Combine(scratchDir, "v15_controls_dualsense.png"));
            }

            controlsScroll?.ScrollToHome();
            Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            PumpFrames();
            using (Bitmap? controlsLightFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(controlsLightFrame);
                controlsLightFrame.Save(Path.Combine(scratchDir, "v15_controls_light.png"));
            }

            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            mainVm.Controls.SelectedLightbarModeChoice = mainVm.Controls.LightbarModeOptions[0];
            mainVm.Controls.ResetMouseSensitivityCommand.Execute(null);
            PumpFrames();

            // English (en-US): every section renders from the second official catalog (M1.5)
            Assert.True(loc.SetLocale("en-US"));
            Assert.Equal("Play", loc.Translate("nav.play"));
            Assert.Equal(100, loc.GetCoverage("en-US").Percentage);
            foreach (LauncherSection section in Enum.GetValues<LauncherSection>())
            {
                mainVm.NavigateTo(section);
                PumpFrames();
                using Bitmap? englishFrame = window.CaptureRenderedFrame();
                Assert.NotNull(englishFrame);
                englishFrame.Save(Path.Combine(scratchDir, $"v10_en_{section.ToString().ToLowerInvariant()}.png"));
            }

            wizard.Open();
            PumpFrames();
            using (Bitmap? englishWizardFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(englishWizardFrame);
                englishWizardFrame.Save(Path.Combine(scratchDir, "v10_en_wizard.png"));
            }
            wizard.Close();

            window.Close();
        }
        finally
        {
            if (Directory.Exists(tempWs))
            {
                Directory.Delete(tempWs, recursive: true);
            }
        }
    }

    [AvaloniaFact]
    public async Task RenderSplash_DarkAndLightThemes_ShowsTheBrandVersionAndLoadingText()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string tempWs = Path.Combine(Path.GetTempPath(), $"ll-ui-splash-{Guid.NewGuid():N}");
        try
        {
            using ServiceProvider provider = global::LL.App.App.BuildServiceProvider(new WorkspacePaths(repoRoot, tempWs));
            ILocalizationService loc = provider.GetRequiredService<ILocalizationService>();
            Loc.SetCurrent(loc);

            // Same preparation as a real start, with English saved as the user's language.
            Assert.True((await provider.GetRequiredService<IUserSettingsStore>().SaveAsync(new UserSettings { LocaleCode = "en-US" })).IsSuccess);
            await global::LL.App.App.PrepareSplashAsync(provider, loc);
            Assert.Equal("Loading your runtimes and settings...", loc.Translate("splash.loading"));
            loc.SetLocale("pt-BR");
            string scratchDir = Environment.GetEnvironmentVariable("LL_UI_SCREENSHOT_DIR") ?? Path.Combine(tempWs, "frames");
            Directory.CreateDirectory(scratchDir);

            foreach ((ThemeVariant theme, string name) in new[] { (ThemeVariant.Dark, "splash_dark.png"), (ThemeVariant.Light, "splash_light.png") })
            {
                Application.Current!.RequestedThemeVariant = theme;
                SplashWindow splash = new() { DataContext = new SplashViewModel(loc) };
                splash.Show();
                PumpFrames();

                string[] texts = [.. Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(splash)
                    .OfType<Avalonia.Controls.TextBlock>()
                    .Select(static t => t.Text ?? string.Empty)];
                Assert.Contains("Carregando seus runtimes e configurações...", texts);
                Assert.Contains($"v{UpdatesViewModel.CurrentAppVersion.ToString(3)}", texts);
                Assert.DoesNotContain(texts, static t => t.Contains("[missing:", StringComparison.Ordinal));
                using (Bitmap? frame = splash.CaptureRenderedFrame())
                {
                    Assert.NotNull(frame);
                    frame.Save(Path.Combine(scratchDir, name));
                }

                splash.Close();
            }
        }
        finally
        {
            if (Directory.Exists(tempWs))
            {
                Directory.Delete(tempWs, recursive: true);
            }
        }
    }

    private static void PumpFrames()
    {
        for (int i = 0; i < 10; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(30);
        }
    }
}
