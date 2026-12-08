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

            // Replace network release client with deterministic offline release stub for visual verification
            ILarpUpdateService fakeUpdater = Substitute.For<ILarpUpdateService>();
            fakeUpdater.FetchReleasesAsync(Arg.Any<CancellationToken>())
                .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Success(
                [
                    new LarpReleaseInfo(
                        "v2026.12.06-amd-4.6",
                        "amd-4.6: RX 9000 shader crash fixed, ultrawide monitors",
                        DateTimeOffset.UtcNow,
                        "**Shader recompile: yes**\n## Changelog\n### Crashes\n- **RX 9000** crash while building shaders fixed (`amdxc64.dll`).\n- Slow after respawn fixed ([#348](https://github.com/iceboerg00/larp-amd/issues/348)).\n### Display\n- *Ultrawide* monitors now keep the correct aspect ratio.",
                        [])
                ]));
            services.AddSingleton(fakeUpdater);

            ISelfUpdateService fakeSelf = Substitute.For<ISelfUpdateService>();
            fakeSelf.CheckForUpdateAsync(Arg.Any<Version>(), Arg.Any<CancellationToken>())
                .Returns(Result<LarpReleaseInfo?>.Success(null));
            services.AddSingleton(fakeSelf);

            services.AddSingleton<LauncherStateStore>();
            services.AddSingleton<PlayViewModel>();
            services.AddSingleton<GraphicsViewModel>();
            services.AddSingleton<ControlsViewModel>();
            services.AddSingleton<UpdatesViewModel>();
            services.AddSingleton<DiagnosticsViewModel>();
            services.AddSingleton<SettingsViewModel>();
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
            ILarpRuntimeManager runtimeManager = provider.GetRequiredService<ILarpRuntimeManager>();
            foreach (string folder in new[] { "larp-amd-fix-4.2", "larp-old-gone" })
            {
                string binDir = Path.Combine(tempWs, "external", folder, "bin");
                Directory.CreateDirectory(binDir);
                await File.WriteAllTextAsync(Path.Combine(binDir, "larp.exe"), "stub");
                Assert.True((await runtimeManager.RegisterExternalInstallationAsync(Path.GetDirectoryName(binDir)!)).IsSuccess);
            }
            Directory.Delete(Path.Combine(tempWs, "external", "larp-old-gone"), recursive: true);
            Assert.True((await runtimeManager.ActivateTagAsync("amd-4.6.1")).IsSuccess);

            await mainVm.Play.VerifyInstallationsAsync();
            await mainVm.Play.RefreshInstallationsAsync();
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

            // Home release highlights are structured Markdown blocks (no raw ** / ` tokens)
            Assert.NotEmpty(mainVm.Play.LatestReleaseHighlights);
            Assert.All(mainVm.Play.LatestReleaseHighlights, static block =>
                Assert.DoesNotContain(block.Spans, static s => s.Text.Contains("**", StringComparison.Ordinal) || s.Text.Contains('`')));

            Avalonia.Controls.ScrollViewer? sv = Avalonia.VisualTree.VisualExtensions.FindDescendantOfType<Avalonia.Controls.ScrollViewer>(window);
            Assert.NotNull(sv);
            sv.ScrollToEnd();
            PumpFrames();
            using (Bitmap? homeBottomFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(homeBottomFrame);
                homeBottomFrame.Save(Path.Combine(scratchDir, "v3_home_bottom_expanded.png"));
            }

            mainVm.Play.ToggleHardwareExpanded();
            mainVm.Play.ToggleNotificationsExpanded();
            mainVm.Play.ToggleReleasesExpanded();
            PumpFrames();
            sv.ScrollToEnd();
            PumpFrames();
            using (Bitmap? homeCollapsedFrame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(homeCollapsedFrame);
                homeCollapsedFrame.Save(Path.Combine(scratchDir, "v3_home_bottom_collapsed.png"));
            }

            mainVm.Play.ToggleHardwareExpanded();
            mainVm.Play.ToggleNotificationsExpanded();
            mainVm.Play.ToggleReleasesExpanded();

            // Installation picker dropdown with origin badges
            Avalonia.Controls.ComboBox? installCombo = Avalonia.VisualTree.VisualExtensions
                .GetVisualDescendants(window)
                .OfType<Avalonia.Controls.ComboBox>()
                .FirstOrDefault(static c => c.ItemsSource is System.Collections.ObjectModel.ObservableCollection<LocalLarpInstallation>);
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
            }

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
