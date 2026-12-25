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
using LL.Core.Runtimes;
using LL.Core.Saves;
using LL.Core.Security;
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
        if (!Directory.Exists(_tempDir))
        {
            return;
        }

        // Fire-and-forget auto-saves from LauncherStateStore may still be flushing their .tmp file on Windows.
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 19)
                {
                    return;
                }

                Thread.Sleep(100);
            }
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

        bool runningDuringRun = false;
        Func<bool>? runningProbe = null;
        ILarpProcessRunner runner = Substitute.For<ILarpProcessRunner>();
        runner.RunAsync(Arg.Any<string>(), Arg.Any<LarpInvocationPlan>(), Arg.Any<IProgress<string>?>(), Arg.Any<IProgress<int>?>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                // Simulates larp starting, printing coloured tracing output, then crashing.
                ci.ArgAt<IProgress<int>?>(3)?.Report(4242);
                IProgress<string>? output = ci.ArgAt<IProgress<string>?>(2);
                output?.Report("\u001b[2m2026-12-08T01:57:38Z\u001b[0m \u001b[32m INFO\u001b[0m larp: starting");
                output?.Report("   ");
                output?.Report("Error: device removed");
                runningDuringRun = runningProbe?.Invoke() ?? false;
                return Result<LarpRunOutcome>.Success(new LarpRunOutcome(-2005270523, "play.log", "Error: device removed"));
            });

        IFileHasher hasher = Substitute.For<IFileHasher>();
        hasher.ComputeSha256Async(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success(TitleExecutableIntegrity.KnownSha256));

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
            hasher,
            new SaveBackupsViewModel(Substitute.For<ISaveBackupService>(), Substitute.For<IPlatformShell>(), localization, state),
            localization,
            state);
        DiagnosticsViewModel diagVm = new(state, Substitute.For<ILogBundler>(), Substitute.For<IPlatformShell>(), localization, paths);
        runningProbe = () => playVm.IsProcessRunning && playVm.IsOutputCardVisible;

        await playVm.RefreshHardwareAsync();
        playVm.GameExecutablePath = @"D:\Game\game.exe";
        playVm.ApplyRecommendedSettings();

        Assert.True(playVm.CanLaunch);
        Assert.Equal(ConsoleProfile.SeriesX, state.Profile.Console);

        await playVm.LaunchAsync();

        Assert.True(playVm.IsTitleVerified);
        Assert.True(playVm.CanLaunch); // Regression: the Launch button stayed disabled after the session ended.
        Assert.False(playVm.IsLaunching);
        Assert.False(playVm.IsTrustDialogOpen);
        Assert.True(runningDuringRun);
        Assert.False(playVm.IsProcessRunning);
        Assert.Equal(4242, playVm.ProcessId);
        Assert.Equal(["2026-12-08T01:57:38Z  INFO larp: starting", "Error: device removed"], playVm.ProcessOutputLines);
        Assert.Equal("Error: device removed", playVm.ProcessOutputSummary);
        Assert.True(playVm.IsOutputCardVisible);

        for (int i = 0; i < PlayViewModel.MaxProcessOutputLines + 5; i++)
        {
            playVm.AppendProcessOutput($"line {i}");
        }

        Assert.Equal(PlayViewModel.MaxProcessOutputLines, playVm.ProcessOutputLines.Count);
        Assert.Equal($"line {PlayViewModel.MaxProcessOutputLines + 4}", playVm.ProcessOutputLines[^1]);
        playVm.ClearProcessOutput();
        Assert.Empty(playVm.ProcessOutputLines);
        Assert.False(playVm.IsOutputCardVisible);

        Assert.True(diagVm.HasLastAdvice);
        Assert.Equal("Device removed -2005270523", diagVm.LastAdviceText);

        state.UpdateProfile(state.Profile with { NoMods = true, WaveWidth = ShaderWaveWidth.Lanes32 });
        diagVm.ResetDefaults();
        Assert.False(state.Profile.NoMods);
        Assert.Equal(ShaderWaveWidth.Default, state.Profile.WaveWidth);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlayViewModel_UnknownSourceTitle_AsksForTrustBeforeLaunching(bool remember)
    {
        const string unknownSha = "1111111111111111111111111111111111111111111111111111111111111111";
        IHardwareDetector hwDetector = Substitute.For<IHardwareDetector>();
        hwDetector.DetectAsync(Arg.Any<CancellationToken>())
            .Returns(Result<HardwareProfile>.Success(new HardwareProfile(
                HostOs.Windows, "CPU", 16, 32_768, 16_384, "AMD Radeon RX 7800 XT", GpuVendor.Amd,
                GpuArchitecture.AmdRdna3, 16_384, "24.12.1", "0x747E", true)));
        ILarpProcessRunner runner = Substitute.For<ILarpProcessRunner>();
        runner.RunAsync(Arg.Any<string>(), Arg.Any<LarpInvocationPlan>(), Arg.Any<IProgress<string>?>(), Arg.Any<IProgress<int>?>(), Arg.Any<CancellationToken>())
            .Returns(Result<LarpRunOutcome>.Success(new LarpRunOutcome(0)));
        IFileHasher hasher = Substitute.For<IFileHasher>();
        hasher.ComputeSha256Async(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success(unknownSha));
        IConfigSerializer configSerializer = Substitute.For<IConfigSerializer>();
        configSerializer.LoadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result<IniDocument>.Success(IniDocument.Empty()));
        configSerializer.SaveAsync(Arg.Any<string>(), Arg.Any<IniDocument>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        IUserSettingsStore settingsStore = Substitute.For<IUserSettingsStore>();
        settingsStore.SaveAsync(Arg.Any<UserSettings>(), Arg.Any<CancellationToken>()).Returns(Result.Success());

        WorkspacePaths paths = new(_tempDir, _tempDir);
        LauncherStateStore state = new(configSerializer, settingsStore, paths);
        state.UpdateActiveRuntimeTag("amd-4.6");
        LocalizationResolver localization = new();
        PlayViewModel playVm = new(
            hwDetector, new SmartPresetEngine(), runner,
            Substitute.For<ILarpRuntimeManager>(), Substitute.For<ILarpUpdateService>(), Substitute.For<ISelfUpdateService>(),
            new CrashAdvisor(), hasher,
            new SaveBackupsViewModel(Substitute.For<ISaveBackupService>(), Substitute.For<IPlatformShell>(), localization, state),
            localization, state);
        await playVm.RefreshHardwareAsync();
        playVm.GameExecutablePath = @"D:\Game";

        // Unknown digest: banner state + notification, and launching stops at the trust dialog.
        await playVm.LaunchAsync();
        Assert.True(playVm.IsTitleUnknownSource);
        Assert.False(playVm.IsTitleTrustedByUser);
        Assert.Equal(unknownSha, playVm.TitleActualSha256);
        Assert.Equal(Path.Combine(@"D:\Game", LarpConfigMapper.TitleExecutableName), playVm.TitleIntegrityPath);
        Assert.Contains(playVm.Notifications, static n => n.Message == "home.notif_title_unknown_source" || n.Message.Contains("notif_title_unknown_source", StringComparison.Ordinal));
        Assert.True(playVm.IsTrustDialogOpen);
        await runner.DidNotReceiveWithAnyArgs().RunAsync(default!, default!, default, default, default);

        // Declining never launches.
        playVm.CancelTrust();
        Assert.False(playVm.IsTrustDialogOpen);
        await runner.DidNotReceiveWithAnyArgs().RunAsync(default!, default!, default, default, default);

        // Trusting launches; "remember" persists the digest so the next launch skips the dialog.
        await playVm.LaunchAsync();
        playVm.TrustDialogRemember = remember;
        await playVm.ConfirmTrustAndLaunchAsync();
        await runner.ReceivedWithAnyArgs(1).RunAsync(default!, default!, default, default, default);
        Assert.Equal(remember, state.TrustedTitleSha256.Contains(unknownSha));
        Assert.Equal(remember, playVm.IsTitleTrustedByUser);
        Assert.True(playVm.IsTitleUnknownSource);

        // Same session: no second prompt either way (one-time trust or remembered).
        await playVm.LaunchAsync();
        Assert.False(playVm.IsTrustDialogOpen);
        await runner.ReceivedWithAnyArgs(2).RunAsync(default!, default!, default, default, default);
    }

    [Fact]
    public async Task PlayViewModel_StopGame_ClosesGracefullyAndIsNotReportedAsCrash()
    {
        TaskCompletionSource<Result<LarpRunOutcome>> exit = new();
        ILarpProcessRunner runner = CreateHangingRunner(exit, pid: 777);
        runner.RequestCloseAsync(777, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            exit.TrySetResult(Result<LarpRunOutcome>.Success(new LarpRunOutcome(1))); // title returns 1 on shutdown
            return Result.Success();
        });
        (PlayViewModel playVm, LauncherStateStore state) = await CreatePlayVmAsync(runner);

        Task launch = playVm.LaunchAsync();
        Assert.True(playVm.IsLaunching);
        Assert.True(playVm.CanStopGame);
        Assert.False(playVm.CanLaunch);

        await playVm.StopGameAsync();
        await launch;

        await runner.Received(1).RequestCloseAsync(777, Arg.Any<CancellationToken>());
        Assert.False(playVm.IsLaunching);
        Assert.False(playVm.IsStopRequested);
        Assert.Null(state.LastCrashAdvice);
        Assert.Contains("play.status_closed_by_user", playVm.StatusMessage, StringComparison.Ordinal);
        Assert.True(playVm.CanLaunch);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlayViewModel_StopGame_OffersForceCloseWhenGracefulCloseFailsOrTimesOut(bool closeSupported)
    {
        TaskCompletionSource<Result<LarpRunOutcome>> exit = new();
        ILarpProcessRunner runner = CreateHangingRunner(exit, pid: 555);
        runner.RequestCloseAsync(555, Arg.Any<CancellationToken>())
            .Returns(closeSupported ? Result.Success() : Result.Failure("runner.close_unsupported", "no window"));
        (PlayViewModel playVm, LauncherStateStore state) = await CreatePlayVmAsync(runner);
        playVm.GracefulStopTimeout = TimeSpan.FromMilliseconds(30);

        Task launch = playVm.LaunchAsync();
        await playVm.StopGameAsync(); // graceful request; game ignores it
        for (int i = 0; i < 200 && !playVm.IsForceStopAvailable; i++)
        {
            await Task.Delay(10);
        }

        Assert.True(playVm.IsForceStopAvailable);
        Assert.True(playVm.CanStopGame);
        Assert.Contains(closeSupported ? "play.status_close_timeout" : "play.status_close_unsupported", playVm.StatusMessage, StringComparison.Ordinal);

        await playVm.StopGameAsync(); // force: cancels the run (the executor kills the process tree)
        await launch;

        Assert.False(playVm.IsLaunching);
        Assert.Null(state.LastCrashAdvice);
        Assert.Contains("play.status_force_closed", playVm.StatusMessage, StringComparison.Ordinal);
    }

    private static ILarpProcessRunner CreateHangingRunner(TaskCompletionSource<Result<LarpRunOutcome>> exit, int pid)
    {
        ILarpProcessRunner runner = Substitute.For<ILarpProcessRunner>();
        runner.RunAsync(Arg.Any<string>(), Arg.Any<LarpInvocationPlan>(), Arg.Any<IProgress<string>?>(), Arg.Any<IProgress<int>?>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                ci.ArgAt<IProgress<int>?>(3)?.Report(pid);
                CancellationToken token = ci.ArgAt<CancellationToken>(4);
                token.Register(() => exit.TrySetCanceled(token));
                return exit.Task;
            });
        return runner;
    }

    private async Task<(PlayViewModel Vm, LauncherStateStore State)> CreatePlayVmAsync(ILarpProcessRunner runner)
    {
        IHardwareDetector hwDetector = Substitute.For<IHardwareDetector>();
        hwDetector.DetectAsync(Arg.Any<CancellationToken>())
            .Returns(Result<HardwareProfile>.Success(new HardwareProfile(
                HostOs.Windows, "CPU", 16, 32_768, 16_384, "AMD Radeon RX 7800 XT", GpuVendor.Amd,
                GpuArchitecture.AmdRdna3, 16_384, "24.12.1", "0x747E", true)));
        IFileHasher hasher = Substitute.For<IFileHasher>();
        hasher.ComputeSha256Async(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success(TitleExecutableIntegrity.KnownSha256));
        IConfigSerializer configSerializer = Substitute.For<IConfigSerializer>();
        configSerializer.LoadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result<IniDocument>.Success(IniDocument.Empty()));
        configSerializer.SaveAsync(Arg.Any<string>(), Arg.Any<IniDocument>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        WorkspacePaths paths = new(_tempDir, _tempDir);
        LauncherStateStore state = new(configSerializer, Substitute.For<IUserSettingsStore>(), paths);
        state.UpdateActiveRuntimeTag("amd-4.6");
        LocalizationResolver localization = new();
        PlayViewModel playVm = new(
            hwDetector, new SmartPresetEngine(), runner,
            Substitute.For<ILarpRuntimeManager>(), Substitute.For<ILarpUpdateService>(), Substitute.For<ISelfUpdateService>(),
            new CrashAdvisor(), hasher,
            new SaveBackupsViewModel(Substitute.For<ISaveBackupService>(), Substitute.For<IPlatformShell>(), localization, state),
            localization, state);
        await playVm.RefreshHardwareAsync();
        playVm.GameExecutablePath = @"D:\Game\game.exe";
        return (playVm, state);
    }

    [Fact]
    public async Task SaveBackupsViewModel_Restore_TakesSafetyBackupFirstAndIsBlockedWhileRunning()
    {
        string dataDir = Path.Combine(_tempDir, "data");
        LocalLarpInstallation install = new(
            "amd-4.6", "amd-4.6", _tempDir, Path.Combine(_tempDir, "bin", "larp.exe"), dataDir,
            Path.Combine(dataDir, "options.ini"), IsManaged: true);
        SaveBackupInfo backup = new(Path.Combine(_tempDir, "b.zip"), "amd-4.6", DateTimeOffset.UtcNow, SaveBackupKind.Manual, 3, 2048);
        ISaveBackupService service = Substitute.For<ISaveBackupService>();
        service.ListAsync(Arg.Any<CancellationToken>()).Returns(Result<IReadOnlyList<SaveBackupInfo>>.Success([backup]));
        service.CreateAsync(dataDir, "amd-4.6", SaveBackupKind.BeforeRestore, Arg.Any<CancellationToken>())
            .Returns(Result<SaveBackupInfo>.Success(backup with { Kind = SaveBackupKind.BeforeRestore }));
        service.RestoreAsync(backup.FilePath, dataDir, Arg.Any<CancellationToken>()).Returns(Result.Success());

        LauncherStateStore state = new(Substitute.For<IConfigSerializer>(), Substitute.For<IUserSettingsStore>(), new WorkspacePaths(_tempDir, _tempDir));
        state.ActiveInstallation = install;
        SaveBackupsViewModel vm = new(service, Substitute.For<IPlatformShell>(), new LocalizationResolver(), state);
        await vm.RefreshAsync();
        SaveBackupItem item = Assert.Single(vm.Backups);
        Assert.True(vm.HasBackups);

        vm.IsGameRunning = true;
        Assert.False(vm.CanModify);
        vm.RequestRestore(item);
        Assert.False(vm.IsConfirmDialogOpen);

        vm.IsGameRunning = false;
        vm.RequestRestore(item);
        Assert.True(vm.IsConfirmDialogOpen);
        await vm.ConfirmAsync();

        Received.InOrder(() =>
        {
            service.CreateAsync(dataDir, "amd-4.6", SaveBackupKind.BeforeRestore, Arg.Any<CancellationToken>());
            service.RestoreAsync(backup.FilePath, dataDir, Arg.Any<CancellationToken>());
        });
        Assert.Contains("saves.status_restored_with_safety", vm.StatusMessage, StringComparison.Ordinal);
        Assert.False(vm.IsConfirmDialogOpen);
    }

    [Fact]
    public async Task UpdatesViewModel_CheckAndSelectRelease_DetectsShaderRecompileAndWaveReset()
    {
        LarpReleaseInfo release = new(
            "amd-4.6",
            "4.6",
            DateTimeOffset.UtcNow,
            "**Shader recompile: yes**\nIf you had set `wave_lanes = 32`, set it back to `default`.",
            [new ReleaseAssetInfo("larp-amd-4.6.zip", 50L * 1024 * 1024, "https://example.invalid/larp-amd-4.6.zip", "sha256:" + new string('a', 64))]);

        ILarpUpdateService larpUpdater = Substitute.For<ILarpUpdateService>();
        larpUpdater.FetchReleasesAsync(Arg.Any<RuntimeManifest>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Success([release]));

        ILarpRuntimeManager runtimeManager = Substitute.For<ILarpRuntimeManager>();
        runtimeManager.GetInstallationsAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LocalLarpInstallation>>.Success(
            [
                ManagedInstallation("larp-amd/amd-4.6", RuntimeIds.LarpAmd, null),
                ManagedInstallation("larpcity/windows-nvidia/v1.3.0", RuntimeIds.LarpCity, "windows-nvidia")
            ]));
        runtimeManager.GetActiveTagAsync(Arg.Any<CancellationToken>())
            .Returns(Result<string?>.Success("larp-amd/amd-4.6"));

        ISelfUpdateService selfUpdater = Substitute.For<ISelfUpdateService>();
        selfUpdater.CheckForUpdateAsync(Arg.Any<Version>(), Arg.Any<CancellationToken>())
            .Returns(Result<LarpReleaseInfo?>.Success(null));

        LocalizationResolver localization = TemplateResolver();
        LauncherStateStore state = StateWithBundledCatalog();

        UpdatesViewModel vm = new(larpUpdater, runtimeManager, selfUpdater, localization, state, Substitute.For<IAppShutdown>());
        await vm.RefreshLocalStateAsync();
        await vm.CheckForUpdatesAsync();

        Assert.Equal("larp-amd/amd-4.6", state.ActiveRuntimeTag);
        Assert.Equal(RuntimeIds.LarpAmd, vm.SelectedRuntime?.Manifest.Id);
        Assert.Equal("amd-4.6", vm.SelectedRelease?.TagName);
        Assert.True(vm.RequiresShaderRecompile);
        Assert.True(vm.IsCacheImpactFull);
        Assert.True(vm.SuggestsWaveLanesReset);
        Assert.Contains("larp-amd-4.6.zip", vm.PackageText, StringComparison.Ordinal);
        Assert.Contains("updates.checksum_github", vm.ChecksumText, StringComparison.Ordinal);
        Assert.False(vm.CanUseUpdatePackage); // larp-amd publishes no UPDATE package

        Assert.Equal(2, vm.InstalledInstallations.Count);
        InstallationChoice city = vm.InstalledInstallations[1];
        Assert.True(city.IsLarpCity);
        Assert.Equal("windows-nvidia", city.ChannelLabel); // channel id when the label key has no translation
        Assert.False(vm.InstalledInstallations[0].HasChannel); // single-channel runtime
    }

    [Fact]
    public async Task UpdatesViewModel_LarpCity_FiltersByChannelAndRcAndOffersUpdateOverManagedBase()
    {
        LarpReleaseInfo stable = new(
            "v1.3.0", "1.3.0", DateTimeOffset.UtcNow.AddDays(-2),
            "## Shader cache impact: NONE",
            [
                new ReleaseAssetInfo("larp-v1.3.0-windows-FULL.zip", 900L * 1024 * 1024, "https://example.invalid/f", "sha256:" + new string('b', 64)),
                new ReleaseAssetInfo("larp-v1.3.0-windows-UPDATE.zip", 40L * 1024 * 1024, "https://example.invalid/u", "sha256:" + new string('c', 64)),
                new ReleaseAssetInfo("larp-v1.3.0-amd-windows-amd-FULL.zip", 900L * 1024 * 1024, "https://example.invalid/a")
            ],
            IsPrerelease: false,
            RuntimeId: RuntimeIds.LarpCity);
        LarpReleaseInfo rc = stable with { TagName = "v1.4.0-rc1", Title = "1.4.0 RC1", PublishedAt = DateTimeOffset.UtcNow, IsPrerelease = true };

        ILarpUpdateService larpUpdater = Substitute.For<ILarpUpdateService>();
        larpUpdater.FetchReleasesAsync(Arg.Any<RuntimeManifest>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Success([rc, stable]));
        larpUpdater.InstallReleaseAsync(Arg.Any<RuntimeInstallRequest>(), Arg.Any<IProgress<double>?>(), Arg.Any<CancellationToken>())
            .Returns(Result<RuntimeInstallOutcome>.Failure("update.checksum_mismatch", "raw"));

        ILarpRuntimeManager runtimeManager = Substitute.For<ILarpRuntimeManager>();
        runtimeManager.GetInstallationsAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LocalLarpInstallation>>.Success(
                [ManagedInstallation("larpcity/windows-nvidia/v1.2.0", RuntimeIds.LarpCity, "windows-nvidia")]));

        LauncherStateStore state = StateWithBundledCatalog();
        UpdatesViewModel vm = new(larpUpdater, runtimeManager, Substitute.For<ISelfUpdateService>(), TemplateResolver(), state, Substitute.For<IAppShutdown>());
        await vm.RefreshLocalStateAsync();
        vm.SelectedRuntime = vm.RuntimeOptions.Single(o => o.Manifest.Id == RuntimeIds.LarpCity);
        vm.SelectedChannel = vm.ChannelOptions.Single(o => o.Channel?.Id == "windows-nvidia");
        await vm.CheckForUpdatesAsync();

        Assert.True(vm.HasChannelChoice);
        Assert.Equal(["v1.3.0"], vm.AvailableReleases.Select(r => r.TagName));
        Assert.True(vm.IsCacheImpactNone);
        Assert.True(vm.CanUseUpdatePackage);
        Assert.Contains("larpcity/windows-nvidia/v1.2.0", vm.UpdateModeText, StringComparison.Ordinal);

        vm.UseUpdatePackage = true;
        Assert.Contains("UPDATE.zip", vm.PackageText, StringComparison.Ordinal);

        vm.IncludePrereleases = true;
        Assert.Equal(["v1.4.0-rc1", "v1.3.0"], vm.AvailableReleases.Select(r => r.TagName));
        Assert.True(state.IncludePrereleasesFor(RuntimeIds.LarpCity));
        Assert.Equal("windows-nvidia", state.PreferredChannelFor(RuntimeIds.LarpCity));

        // The AMD channel only has a FULL package and no UPDATE base.
        vm.SelectedChannel = vm.ChannelOptions.Single(o => o.Channel?.Id == "windows-amd");
        Assert.False(vm.CanUseUpdatePackage);
        Assert.True(vm.IsChecksumMissing);

        vm.SelectedChannel = vm.ChannelOptions.Single(o => o.Channel?.Id == "windows-nvidia");
        vm.SelectedRelease = vm.AvailableReleases.Single(r => r.TagName == "v1.3.0");
        vm.UseUpdatePackage = true;
        await vm.InstallSelectedReleaseAsync();
        await larpUpdater.Received(1).InstallReleaseAsync(
            Arg.Is<RuntimeInstallRequest>(r => r.Mode == RuntimeInstallMode.IncrementalUpdate && r.BaseInstallationId == "larpcity/windows-nvidia/v1.2.0" && r.Channel.Id == "windows-nvidia"),
            Arg.Any<IProgress<double>?>(),
            Arg.Any<CancellationToken>());
        Assert.Contains("updates.error_checksum_mismatch", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UpdatesViewModel_CatalogDownFlagAndHttp404_ShowDownStateAndWarning()
    {
        RuntimeManifest miniXs = LoadBundledManifest(RuntimeIds.MiniXS);
        RuntimeManifest larpCity = LoadBundledManifest(RuntimeIds.LarpCity);
        Assert.True(miniXs.IsDown);
        Assert.False(larpCity.IsDown);

        IRuntimeCatalogService catalog = Substitute.For<IRuntimeCatalogService>();
        RuntimeCatalogLoadReport report = new(RuntimeCatalog.Create([larpCity, miniXs]), []);
        catalog.GetCatalogAsync(Arg.Any<CancellationToken>()).Returns(report);
        catalog.ReloadAsync(Arg.Any<CancellationToken>()).Returns(report);

        LauncherStateStore state = new(
            Substitute.For<IConfigSerializer>(),
            Substitute.For<IUserSettingsStore>(),
            new WorkspacePaths(_tempDir, _tempDir),
            catalog);

        ILarpUpdateService updater = Substitute.For<ILarpUpdateService>();
        updater.FetchReleasesAsync(Arg.Is<RuntimeManifest>(m => m.Id == RuntimeIds.LarpCity), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Failure("github.not_found", "GitHub Releases returned HTTP 404 (Not Found)."));

        ILarpRuntimeManager runtimeManager = Substitute.For<ILarpRuntimeManager>();
        runtimeManager.GetInstallationsAsync(Arg.Any<CancellationToken>()).Returns(Result<IReadOnlyList<LocalLarpInstallation>>.Success([]));
        runtimeManager.GetActiveTagAsync(Arg.Any<CancellationToken>()).Returns(Result<string?>.Success(null));

        UpdatesViewModel vm = new(updater, runtimeManager, Substitute.For<ISelfUpdateService>(), TemplateResolver(), state, Substitute.For<IAppShutdown>());
        await vm.RefreshLocalStateAsync();

        // 1) Runtime returning 404 flips IsDown dynamically
        vm.SelectedRuntime = vm.RuntimeOptions.Single(o => o.Manifest.Id == RuntimeIds.LarpCity);
        await vm.CheckForUpdatesAsync();
        Assert.True(vm.IsSelectedRuntimeDown);
        Assert.Contains("updates.down_warning", vm.DownWarning, StringComparison.Ordinal);
        Assert.Contains("updates.error_not_found", vm.StatusMessage, StringComparison.Ordinal);
        Assert.True(vm.RuntimeOptions.Single(o => o.Manifest.Id == RuntimeIds.LarpCity).IsDown);

        // 2) Runtime marked down: true in catalog shows DOWN immediately without hitting network
        vm.SelectedRuntime = vm.RuntimeOptions.Single(o => o.Manifest.Id == RuntimeIds.MiniXS);
        await vm.CheckForUpdatesAsync();
        Assert.True(vm.IsSelectedRuntimeDown);
        Assert.Contains("updates.down_warning", vm.DownWarning, StringComparison.Ordinal);
        await updater.DidNotReceive().FetchReleasesAsync(Arg.Is<RuntimeManifest>(m => m.Id == RuntimeIds.MiniXS), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAndUpdates_DeleteInstallation_SyncsBothScreensImmediately()
    {
        WorkspacePaths paths = new(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..")), _tempDir);
        ServiceCollection services = new();
        LL.Infrastructure.DependencyInjection.ServiceCollectionExtensions.AddLlServices(services, paths);
        services.AddSingleton(Substitute.For<ILarpUpdateService>());
        services.AddSingleton(Substitute.For<ISelfUpdateService>());
        services.AddSingleton(Substitute.For<IAppShutdown>());
        services.AddSingleton<LauncherStateStore>();
        services.AddSingleton<SaveBackupsViewModel>();
        services.AddSingleton<PlayViewModel>();
        services.AddSingleton<UpdatesViewModel>();

        using ServiceProvider provider = services.BuildServiceProvider();
        LauncherStateStore state = provider.GetRequiredService<LauncherStateStore>();
        await state.EnsureRuntimeCatalogAsync();

        ILarpRuntimeManager runtimeManager = provider.GetRequiredService<ILarpRuntimeManager>();
        string exeA = Path.Combine(paths.GetRuntimeDirectory("amd-4.6"), "bin");
        string exeB = Path.Combine(paths.GetRuntimeDirectory("amd-4.6.1"), "bin");
        Directory.CreateDirectory(exeA);
        Directory.CreateDirectory(exeB);
        await File.WriteAllTextAsync(Path.Combine(exeA, "larp.exe"), "a");
        await File.WriteAllTextAsync(Path.Combine(exeB, "larp.exe"), "b");
        Assert.True((await runtimeManager.ActivateTagAsync("amd-4.6.1")).IsSuccess);

        PlayViewModel play = provider.GetRequiredService<PlayViewModel>();
        UpdatesViewModel updates = provider.GetRequiredService<UpdatesViewModel>();
        await play.RefreshInstallationsAsync();
        await updates.RefreshLocalStateAsync();
        Assert.Equal(2, updates.InstalledRows.Count);

        // 1) Delete active runtime from Play -> Updates updates immediately
        play.RequestDeleteInstallation();
        await play.ConfirmDeleteInstallationAsync();
        await Task.Delay(80);
        Assert.Single(play.Installations);
        Assert.Single(updates.InstalledRows);

        // 2) Uninstall remaining runtime from Updates -> Play updates immediately
        updates.RequestDeleteInstallation(updates.InstalledRows[0]);
        Assert.True(updates.IsDeleteDialogOpen);
        await updates.ConfirmDeleteInstallationAsync();
        await Task.Delay(80);
        Assert.Empty(updates.InstalledRows);
        Assert.Empty(play.Installations);
        Assert.Null(state.ActiveInstallation);
    }

    [Fact]
    public async Task UpdatesViewModel_OverwritePreviousVersion_PassesReplaceBaseInstallation()
    {
        LauncherStateStore state = StateWithBundledCatalog();
        await state.EnsureRuntimeCatalogAsync();
        state.UpdateHardware(new HardwareProfile(HostOs.Windows, "CPU", 16, 32_768, 16_384, "RTX 4080", GpuVendor.Nvidia, GpuArchitecture.Unknown, 16_384, null, null, true));

        LocalLarpInstallation v120 = ManagedInstallation("larpcity/windows-nvidia/v1.2.0", RuntimeIds.LarpCity, "windows-nvidia") with { DisplayName = "v1.2.0" };
        ILarpRuntimeManager runtimeManager = Substitute.For<ILarpRuntimeManager>();
        runtimeManager.GetInstallationsAsync(Arg.Any<CancellationToken>()).Returns(Result<IReadOnlyList<LocalLarpInstallation>>.Success([v120]));
        runtimeManager.GetActiveTagAsync(Arg.Any<CancellationToken>()).Returns(Result<string?>.Success(v120.Id));
        runtimeManager.GetActiveInstallationAsync(Arg.Any<CancellationToken>()).Returns(Result<LocalLarpInstallation?>.Success(v120));

        LarpReleaseInfo v130 = new(
            "v1.3.0",
            "v1.3.0",
            DateTimeOffset.UtcNow,
            "> - **Shader cache impact: NONE.**",
            [
                new ReleaseAssetInfo("larp-v1.3.0-windows-FULL.zip", 130_000_000, "https://example.invalid/full.zip", "sha256:" + new string('a', 64)),
                new ReleaseAssetInfo("larp-v1.3.0-windows-UPDATE.zip", 17_000_000, "https://example.invalid/update.zip", "sha256:" + new string('b', 64))
            ],
            false,
            RuntimeIds.LarpCity);

        ILarpUpdateService updater = Substitute.For<ILarpUpdateService>();
        updater.FetchReleasesAsync(Arg.Any<RuntimeManifest>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Success([v130]));
        updater.InstallReleaseAsync(Arg.Any<RuntimeInstallRequest>(), Arg.Any<IProgress<double>?>(), Arg.Any<CancellationToken>())
            .Returns(Result<RuntimeInstallOutcome>.Success(new RuntimeInstallOutcome(v120, "pkg.zip", new string('a', 64))));

        UpdatesViewModel vm = new(updater, runtimeManager, Substitute.For<ISelfUpdateService>(), TemplateResolver(), state, Substitute.For<IAppShutdown>());
        await vm.RefreshLocalStateAsync();
        vm.SelectedRuntime = vm.RuntimeOptions.Single(o => o.Manifest.Id == RuntimeIds.LarpCity);
        vm.SelectedChannel = vm.ChannelOptions.Single(o => o.Channel?.Id == "windows-nvidia");
        await vm.CheckForUpdatesAsync();

        Assert.True(vm.CanOverwritePreviousVersion);
        vm.UseUpdatePackage = false;
        vm.OverwritePreviousVersion = true;
        Assert.Contains("updates.overwrite_full", vm.OverwritePreviousVersionText, StringComparison.Ordinal);
        await vm.InstallSelectedReleaseAsync();
        await updater.Received(1).InstallReleaseAsync(
            Arg.Is<RuntimeInstallRequest>(r => r.Mode == RuntimeInstallMode.Full && r.BaseInstallationId == v120.Id && r.ReplaceBaseInstallation),
            Arg.Any<IProgress<double>?>(),
            Arg.Any<CancellationToken>());

        vm.UseUpdatePackage = true;
        Assert.Contains("updates.overwrite_incremental", vm.OverwritePreviousVersionText, StringComparison.Ordinal);
        await vm.InstallSelectedReleaseAsync();
        await updater.Received(1).InstallReleaseAsync(
            Arg.Is<RuntimeInstallRequest>(r => r.Mode == RuntimeInstallMode.IncrementalUpdate && r.BaseInstallationId == v120.Id && r.ReplaceBaseInstallation),
            Arg.Any<IProgress<double>?>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayViewModel_VerifyGameIntegrity_PersistsReportAndShowsMismatches()
    {
        WorkspacePaths paths = new(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..")), _tempDir);
        IGameIntegrityService integrity = Substitute.For<IGameIntegrityService>();
        GameIntegrityReport failedReport = new(
            new DateTimeOffset(2026, 12, 15, 22, 50, 0, TimeSpan.Zero),
            @"A:\Game",
            109,
            107,
            [
                new GameFileMismatch("anim.rpf", GameFileIssueKind.HashMismatch, 100, 100, "a", "b"),
                new GameFileMismatch("missing.rpf", GameFileIssueKind.Missing, 200, null, "c", null)
            ]);
        integrity.VerifyAsync(Arg.Any<string>(), Arg.Any<IProgress<GameIntegrityProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(Result<GameIntegrityReport>.Success(failedReport));

        LauncherStateStore state = StateWithBundledCatalog();
        PlayViewModel play = new(
            Substitute.For<IHardwareDetector>(),
            new SmartPresetEngine(),
            Substitute.For<ILarpProcessRunner>(),
            Substitute.For<ILarpRuntimeManager>(),
            Substitute.For<ILarpUpdateService>(),
            Substitute.For<ISelfUpdateService>(),
            new CrashAdvisor(),
            Substitute.For<IFileHasher>(),
            new SaveBackupsViewModel(Substitute.For<ISaveBackupService>(), Substitute.For<IPlatformShell>(), TemplateResolver(), state),
            TemplateResolver(),
            state,
            integrity);

        play.GameExecutablePath = @"A:\Game\game_scarlett_master.exe";
        await play.VerifyGameIntegrityAsync();

        Assert.True(play.HasGameIntegrityReport);
        Assert.False(play.IsGameIntegrityValid);
        Assert.True(play.IsGameIntegrityInvalid);
        Assert.True(play.HasGameIntegrityMismatches);
        Assert.Equal(2, play.GameIntegrityMismatches.Count);
        Assert.Equal("anim.rpf", play.GameIntegrityMismatches[0].RelativePath);
        Assert.NotNull(state.LastGameIntegrityReport);
    }

    [Fact]
    public async Task GraphicsAndControls_FollowTheActiveRuntimesCapabilitiesAndExtraOptions()
    {
        LauncherStateStore state = StateWithBundledCatalog();
        await state.EnsureRuntimeCatalogAsync();
        state.UpdateHardware(new HardwareProfile(HostOs.Windows, "CPU", 16, 32_768, 16_384, "RTX 4080", GpuVendor.Nvidia, GpuArchitecture.Unknown, 16_384, null, null, true));
        LocalizationResolver localization = TemplateResolver();

        GraphicsViewModel graphics = new(state, localization);
        ControlsViewModel controls = new(state, localization);

        // larp-amd (nothing active): none of LarpCity's settings, no DittoSR, no manifest extras.
        Assert.True(graphics.ActiveRuntime.IsLarpAmd);
        Assert.False(graphics.HasRuntimeSection);
        Assert.DoesNotContain(graphics.UpscalerOptions, static o => o.Value == UpscalerMode.DittoSr);
        Assert.False(graphics.HasExtraGraphicsOptions);
        Assert.False(controls.ShowDualSenseHaptics);
        Assert.Equal("SeriesX", graphics.ConsoleOptions[0].Label); // label falls back to the value when untranslated

        await state.ApplyInstallationAsync(ManagedInstallation("larpcity/windows-nvidia/v1.3.0", RuntimeIds.LarpCity, "windows-nvidia"));

        Assert.True(graphics.ActiveRuntime.IsLarpCity);
        Assert.Equal("windows-nvidia", graphics.ActiveRuntime.ChannelLabel);
        Assert.True(graphics.ShowReflex && graphics.ShowFrameGenMultiplier && graphics.ShowCardBudget && graphics.ShowResolutionAndScale && graphics.ShowRuntimeLanguage);
        Assert.Contains(graphics.UpscalerOptions, static o => o.Value == UpscalerMode.DittoSr);
        Assert.True(controls.ShowDualSenseTouchpad && controls.ShowDualSenseHaptics);

        // extraOptions filtered by GPU vendor: NVIDIA's CVV yes, AMD's pack copies no, Linux-only WIN11 no.
        Assert.Contains(graphics.ExtraGraphicsOptions, static o => o.Key == "LARP_CVV");
        Assert.Contains(graphics.ExtraGraphicsOptions, static o => o.Key == "LARP_NO_TEARING");
        Assert.DoesNotContain(graphics.ExtraGraphicsOptions, static o => o.Key == "LARP_PACK_COPIES");
        Assert.DoesNotContain(graphics.ExtraAdvancedOptions, static o => o.Key == "LARP_WIN11");

        // Only values that differ from the manifest default are kept, so the in-game menu stays in charge of the rest.
        ExtraOptionItem noTearing = graphics.ExtraGraphicsOptions.Single(static o => o.Key == "LARP_NO_TEARING");
        Assert.True(noTearing.IsBool);
        noTearing.BoolValue = true;
        Assert.Equal("1", state.Profile.ExtraEnvironmentOptions["LARP_NO_TEARING"]);
        Assert.Same(noTearing, graphics.ExtraGraphicsOptions.Single(static o => o.Key == "LARP_NO_TEARING")); // edited in place
        noTearing.BoolValue = false;
        Assert.False(state.Profile.ExtraEnvironmentOptions.ContainsKey("LARP_NO_TEARING"));

        graphics.SelectedReflexChoice = graphics.ReflexOptions.Single(static o => o.Value == ReflexMode.Boost);
        graphics.SelectedFrameGenMultiplierChoice = graphics.FrameGenMultiplierOptions.Single(static o => o.Value == 3);
        graphics.SelectedUpscalerScaleChoice = graphics.UpscalerScaleOptions.Single(static o => o.Value == "quality");
        graphics.CardBudgetText = "6144";
        graphics.ResolutionText = "1440p";
        controls.SelectedTriggerStrengthChoice = controls.TriggerStrengthOptions.Single(static o => o.Value == "weak");
        controls.DualSenseHaptics = false;

        LaunchProfile profile = state.Profile;
        Assert.Equal(ReflexMode.Boost, profile.Reflex);
        Assert.Equal(3, profile.FrameGenMultiplier);
        Assert.Equal("quality", profile.UpscalerScale);
        Assert.Equal(6144, profile.CardBudgetMb);
        Assert.Equal("1440p", profile.Resolution);
        Assert.Equal("weak", profile.DualSenseTriggerStrength);
        Assert.False(profile.DualSenseHaptics);

        // Back to "runtime default" stores nothing.
        graphics.SelectedReflexChoice = graphics.ReflexOptions[0];
        Assert.Null(state.Profile.Reflex);

        // Each runtime keeps its own profile: larp-amd still has its defaults.
        await state.ApplyInstallationAsync(ManagedInstallation("larp-amd/amd-4.6", RuntimeIds.LarpAmd, null));
        Assert.Null(state.Profile.CardBudgetMb);
        Assert.False(graphics.HasRuntimeSection);
        await state.ApplyInstallationAsync(ManagedInstallation("larpcity/windows-nvidia/v1.3.0", RuntimeIds.LarpCity, "windows-nvidia"));
        Assert.Equal(6144, state.Profile.CardBudgetMb);
        Assert.Equal("6144", graphics.CardBudgetText);
    }

    [Fact]
    public async Task DiagnosticsViewModel_OffersTheAdvicesFix_ShowsOnlyOverridesTheRuntimeReads_AndReportsTheBundle()
    {
        LauncherStateStore state = StateWithBundledCatalog();
        await state.EnsureRuntimeCatalogAsync();
        LocalizationResolver localization = TemplateResolver();
        ILogBundler bundler = Substitute.For<ILogBundler>();
        IPlatformShell shell = Substitute.For<IPlatformShell>();
        string bundle = Path.Combine(_tempDir, "logs", "ll-logs.zip");
        bundler.CreateSanitizedBundleAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success(bundle), Result<string>.Failure("logs.failed", "disk full"));
        DiagnosticsViewModel diagnostics = new(state, bundler, shell, localization, new WorkspacePaths(_tempDir, _tempDir));
        LauncherSection? navigated = null;
        diagnostics.NavigateRequested += (_, section) => navigated = section;

        // larp-amd: shader overrides shown, nothing changed, the literal "default" is shown as an empty box.
        Assert.True(diagnostics.ShowShaderOptions);
        Assert.False(diagnostics.HasOverrides);
        Assert.Equal(string.Empty, diagnostics.AmdLeaveOut);

        // The advice offers exactly its fix.
        state.UpdateLastCrashAdvice(new CrashAdvice("amd", "crash.amd_shader_compiler", new Dictionary<string, string>(), RecommendedFixAction.UpdateLarpOrSetWaveLanes32));
        Assert.True(diagnostics.HasLastAdvice && diagnostics.CanUseWave32FromAdvice && diagnostics.CanOpenUpdatesFromAdvice);
        Assert.False(diagnostics.CanExportFromAdvice);
        diagnostics.UseWave32Command.Execute(null);
        Assert.Equal(ShaderWaveWidth.Lanes32, state.Profile.WaveWidth);
        Assert.False(diagnostics.CanUseWave32FromAdvice);
        Assert.Equal(1, diagnostics.ChangedOverrideCount);
        diagnostics.OpenUpdatesCommand.Execute(null);
        Assert.Equal(LauncherSection.Updates, navigated);
        diagnostics.DismissAdviceCommand.Execute(null);
        Assert.False(diagnostics.HasLastAdvice);
        Assert.Null(state.LastCrashAdvice);

        // Bundle: success shows the file and opens its folder; a failure replaces it with the error.
        await diagnostics.ExportSanitizedLogsCommand.ExecuteAsync(null);
        Assert.True(diagnostics.HasExportedBundle);
        Assert.Equal("ll-logs.zip", diagnostics.ExportedBundleName);
        await diagnostics.OpenBundleFolderCommand.ExecuteAsync(null);
        await shell.Received(1).RevealPathAsync(bundle, Arg.Any<CancellationToken>());
        await diagnostics.ExportSanitizedLogsCommand.ExecuteAsync(null);
        Assert.False(diagnostics.HasExportedBundle);
        Assert.True(diagnostics.HasExportError);

        // LarpCity ignores wave width, compile threads and AMD exclusions: hidden and not counted.
        await state.ApplyInstallationAsync(ManagedInstallation("larpcity/windows-amd/v1.3.0", RuntimeIds.LarpCity, "windows-amd"));
        Assert.False(diagnostics.ShowShaderOptions);
        diagnostics.NoMods = true;
        Assert.Equal(1, diagnostics.ChangedOverrideCount);
        diagnostics.ResetDefaultsCommand.Execute(null);
        Assert.False(diagnostics.HasOverrides);
    }

    [Theory]
    [InlineData(@"D:\Local\Game\game.exe", "Game")]
    [InlineData("/home/user/Games/My Game/game.exe", "My Game")]
    [InlineData(@"Z:\home\user\Game\game.exe", "Game")]
    [InlineData(@"C:\game.exe", "game")]
    [InlineData("/game.exe", "game")]
    [InlineData("game.exe", "game")]
    public void TitleFromExecutable_UsesTheFolderName_WhateverTheSeparatorAndHostOs(string path, string expected) =>
        Assert.Equal(expected, PlayViewModel.TitleFromExecutable(path));

    [Fact]
    public async Task ControlsViewModel_OffersALightBarChoiceThatMatchesTheRuntime_AndHidesTriggerFollowUps()
    {
        LauncherStateStore state = StateWithBundledCatalog();
        await state.EnsureRuntimeCatalogAsync();
        LocalizationResolver localization = TemplateResolver();
        ControlsViewModel controls = new(state, localization);

        // Every runtime: the game's own light by default, off, or a colour.
        Assert.False(controls.IsLightbarCustom);
        Assert.Equal(["auto", "off", "custom"], controls.LightbarModeOptions.Select(o => o.Value));
        Assert.Contains("controls.lightbar_follow_game", controls.LightbarModeOptions[0].Label, StringComparison.Ordinal);
        Assert.Equal("auto", controls.SelectedLightbarModeChoice!.Value);
        controls.SelectedLightbarModeChoice = controls.LightbarModeOptions[1];
        Assert.Equal("off", state.Profile.DualSenseLightbar);

        // A custom colour is prefilled, previewed and stored without '#'; an unfinished one keeps the last valid colour.
        controls.SelectedLightbarModeChoice = controls.LightbarModeOptions[2];
        Assert.True(controls.IsLightbarCustom);
        Assert.NotNull(controls.LightbarPreviewBrush);
        controls.LightbarColorText = "#ff2e7e";
        Assert.Equal("FF2E7E", state.Profile.DualSenseLightbar);
        controls.LightbarColorText = "FF2";
        Assert.True(controls.IsLightbarColorInvalid);
        Assert.Null(controls.LightbarPreviewBrush);
        Assert.Equal("FF2E7E", state.Profile.DualSenseLightbar);
        controls.SelectedLightbarModeChoice = controls.LightbarModeOptions[0];
        Assert.Equal("auto", state.Profile.DualSenseLightbar);
        Assert.False(controls.IsLightbarColorInvalid);

        await state.ApplyInstallationAsync(ManagedInstallation("larpcity/windows-amd/v1.3.0", RuntimeIds.LarpCity, "windows-amd"));
        Assert.Equal(3, controls.LightbarModeOptions.Count);
        Assert.True(controls.ShowMouseCamera);

        // Trigger strength only while the adaptive triggers are on.
        Assert.True(controls.ShowTriggerStrength);
        controls.DualSenseTriggers = false;
        Assert.False(controls.ShowTriggerStrength);

        // Sensitivity reset.
        controls.MouseSensitivity = 2.5;
        Assert.False(controls.IsMouseSensitivityDefault);
        controls.ResetMouseSensitivityCommand.Execute(null);
        Assert.True(controls.IsMouseSensitivityDefault);
        Assert.Equal(1.0, state.Profile.MouseSensitivity);
    }

    [Fact]
    public async Task GraphicsViewModel_HidesSettingsThatDoNothing_AndAppliesTheRecommendedProfile()
    {
        LauncherStateStore state = StateWithBundledCatalog();
        await state.EnsureRuntimeCatalogAsync();
        LocalizationResolver localization = TemplateResolver();
        GraphicsViewModel graphics = new(state, localization);

        // No hardware yet: nothing to recommend.
        Assert.False(graphics.HasRecommendation);

        state.UpdateHardware(new HardwareProfile(HostOs.Windows, "CPU", 16, 32_768, 16_384, "RX 7900", GpuVendor.Amd, GpuArchitecture.Unknown, 16_384, null, null, true));
        await state.ApplyInstallationAsync(ManagedInstallation("larpcity/windows-amd/v1.3.0", RuntimeIds.LarpCity, "windows-amd"));

        // Reflex is NVIDIA-only even though LarpCity supports it.
        Assert.False(graphics.ShowReflex);

        // Frame-generation follow-ups only while frame generation is on; upscaler scale only with an upscaler.
        graphics.SelectedFrameGenerationChoice = graphics.FrameGenerationOptions.Single(static o => o.Value == FrameGenerationMode.Off);
        Assert.False(graphics.IsFrameGenerationOn);
        Assert.False(graphics.ShowFrameGenMultiplierRow);
        graphics.SelectedFrameGenerationChoice = graphics.FrameGenerationOptions.Single(static o => o.Value == FrameGenerationMode.Fsr2x);
        Assert.True(graphics.IsFrameGenerationOn && graphics.ShowFrameGenMultiplierRow);
        graphics.SelectedUpscalerChoice = graphics.UpscalerOptions.Single(static o => o.Value == UpscalerMode.Off);
        Assert.False(graphics.ShowUpscalerScaleRow);

        // One click back to what Play recommends for this PC.
        Assert.True(graphics.HasRecommendation);
        graphics.SelectedConsoleChoice = graphics.ConsoleOptions.Single(static o => o.Value == ConsoleProfile.SeriesS);
        Assert.False(graphics.IsRecommendedApplied);
        graphics.ApplyRecommendedCommand.Execute(null);
        Assert.True(graphics.IsRecommendedApplied);

        // The Advanced accordion starts collapsed.
        Assert.False(graphics.IsAdvancedExpanded);
        graphics.ToggleAdvancedExpandedCommand.Execute(null);
        Assert.True(graphics.IsAdvancedExpanded);
    }

    [Fact]
    public async Task OptionChoiceViewModels_RebuildTranslatedLabelsWhenCatalogsLoadAfterConstruction()
    {
        // App.axaml.cs resolves MainWindowViewModel (and its child VMs) before InitializeStartupAsync calls LoadCatalogs.
        LauncherStateStore state = StateWithBundledCatalog();
        await state.EnsureRuntimeCatalogAsync();
        await state.ApplyInstallationAsync(ManagedInstallation("larpcity/windows-nvidia/v1.3.0", RuntimeIds.LarpCity, "windows-nvidia"));

        LocalizationResolver localization = new();
        ControlsViewModel controls = new(state, localization);
        GraphicsViewModel graphics = new(state, localization);
        DiagnosticsViewModel diagnostics = new(state, Substitute.For<ILogBundler>(), Substitute.For<IPlatformShell>(), localization, new WorkspacePaths(_tempDir, _tempDir));

        Assert.Contains(controls.TriggerStrengthOptions, static o => o.Label.StartsWith("[missing:", StringComparison.Ordinal));

        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        Result<IReadOnlyList<LocaleCatalog>> loaded = await new LL.Infrastructure.Localization.JsonLocaleLoader(
            new WorkspacePaths(repoRoot, _tempDir)).LoadAllAsync();
        Assert.True(loaded.IsSuccess);
        localization.LoadCatalogs(loaded.Value);

        Assert.DoesNotContain(controls.TriggerStrengthOptions, static o => o.Label.StartsWith("[missing:", StringComparison.Ordinal));
        Assert.DoesNotContain(controls.InputModeOptions, static o => o.Label.StartsWith("[missing:", StringComparison.Ordinal));
        Assert.DoesNotContain(controls.PromptStyleOptions, static o => o.Label.StartsWith("[missing:", StringComparison.Ordinal));
        Assert.DoesNotContain(graphics.UpscalerOptions, static o => o.Label.StartsWith("[missing:", StringComparison.Ordinal));
        Assert.DoesNotContain(diagnostics.WaveWidthOptions, static o => o.Label.StartsWith("[missing:", StringComparison.Ordinal));
        Assert.Contains(controls.TriggerStrengthOptions, static o => o.Value == "strong" && !o.Label.Contains("missing", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SettingsViewModel_ListsCatalogRuntimesAndReloads()
    {
        LauncherStateStore state = StateWithBundledCatalog();
        await state.EnsureRuntimeCatalogAsync();
        IPlatformShell shell = Substitute.For<IPlatformShell>();
        WorkspacePaths paths = new(_tempDir, _tempDir);

        SettingsViewModel vm = new(TemplateResolver(), Substitute.For<ILocaleLoader>(), shell, state, paths);

        Assert.Equal([RuntimeIds.LarpAmd, RuntimeIds.LarpCity], vm.CatalogRuntimes.Select(static r => r.Id));
        Assert.All(vm.CatalogRuntimes, static r => Assert.True(r.IsBuiltIn));
        Assert.Contains("windows-amd", vm.CatalogRuntimes[1].ChannelsText, StringComparison.Ordinal);
        Assert.False(vm.HasCatalogIssues);

        await vm.ReloadRuntimeCatalogAsync();
        Assert.Contains("settings.catalog_reloaded", vm.CatalogStatus, StringComparison.Ordinal);

        await vm.OpenRuntimeCatalogFolderAsync();
        Assert.True(Directory.Exists(paths.UserRuntimeCatalogDirectory));
        await shell.Received(1).RevealPathAsync(paths.UserRuntimeCatalogDirectory, Arg.Any<CancellationToken>());

        // Each runtime links to its own project page (no hard-coded larp-amd button any more).
        RuntimeCatalogEntry larpCity = vm.CatalogRuntimes.Single(static r => r.Id == RuntimeIds.LarpCity);
        Assert.Equal("larpcity/larp", larpCity.SourceText);
        Assert.True(larpCity.HasProjectUrl);
        await vm.OpenRuntimeProjectCommand.ExecuteAsync(larpCity);
        await shell.Received(1).OpenUrlAsync("https://git.larpcity.xyz/larpcity/larp", Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(RuntimeSourceKind.GitHub, null, null, "https://github.com/owner/repo")]
    [InlineData(RuntimeSourceKind.Forgejo, "https://git.example.org/", null, "https://git.example.org/owner/repo")]
    [InlineData(RuntimeSourceKind.Forgejo, null, null, null)]
    [InlineData(RuntimeSourceKind.GitHub, null, "https://example.org/fork", "https://example.org/fork")]
    public void SettingsViewModel_ProjectUrlPrefersTheHomepage_ThenTheRepository(RuntimeSourceKind kind, string? baseUrl, string? homepage, string? expected) =>
        Assert.Equal(expected, SettingsViewModel.ProjectUrlOf(new RuntimeSource("owner", "repo", homepage, kind, baseUrl is null ? null : new Uri(baseUrl))));

    [Fact]
    public async Task ExperimentalRuntime_IsMarkedInUpdatesAndSettingsAndWarnsWhenSelected()
    {
        ILarpRuntimeManager runtimeManager = Substitute.For<ILarpRuntimeManager>();
        runtimeManager.GetInstallationsAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LocalLarpInstallation>>.Success(
                [ManagedInstallation("larpcity-neo/windows-nvidia/neo-t6", RuntimeIds.LarpCityNeo, "windows-nvidia")]));
        LauncherStateStore state = StateWithBundledCatalog(includeNeo: true);
        UpdatesViewModel vm = new(Substitute.For<ILarpUpdateService>(), runtimeManager, Substitute.For<ISelfUpdateService>(), new LocalizationResolver(), state, Substitute.For<IAppShutdown>());
        await vm.RefreshLocalStateAsync();

        Assert.Equal(RuntimeIds.LarpCityNeo, vm.RuntimeOptions[^1].Manifest.Id);
        Assert.True(vm.RuntimeOptions[^1].IsExperimental);
        Assert.False(vm.HasExperimentalWarning);
        Assert.True(Assert.Single(vm.InstalledInstallations).IsExperimental);

        vm.SelectedRuntime = vm.RuntimeOptions[^1];
        Assert.True(vm.HasExperimentalWarning);
        Assert.Contains("updates.experimental_warning", vm.ExperimentalWarning, StringComparison.Ordinal);

        vm.SelectedRuntime = vm.RuntimeOptions[0];
        Assert.False(vm.HasExperimentalWarning);

        await state.EnsureRuntimeCatalogAsync();
        SettingsViewModel settings = new(TemplateResolver(), Substitute.For<ILocaleLoader>(), Substitute.For<IPlatformShell>(), state, new WorkspacePaths(_tempDir, _tempDir));
        Assert.Equal([false, false, true], settings.CatalogRuntimes.Select(static r => r.IsExperimental));
    }

    [Fact]
    public async Task InstallationPickers_ShowEachFoldersSizeAndItsShaderCacheInsteadOfItsPath()
    {
        LocalLarpInstallation installed = ManagedInstallation("larpcity/windows-nvidia/v1.3.0", RuntimeIds.LarpCity, "windows-nvidia");
        ILarpRuntimeManager runtimeManager = Substitute.For<ILarpRuntimeManager>();
        runtimeManager.GetInstallationsAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LocalLarpInstallation>>.Success([installed]));
        runtimeManager.GetInstallationDiskUsageAsync(installed, Arg.Any<CancellationToken>())
            .Returns(Result<InstallationDiskUsage>.Success(new InstallationDiskUsage(3L * 1024 * 1024 * 1024 / 2, 700L * 1024 * 1024, IsShaderCacheShared: true)));
        UpdatesViewModel vm = new(Substitute.For<ILarpUpdateService>(), runtimeManager, Substitute.For<ISelfUpdateService>(), TemplateResolver(), StateWithBundledCatalog(), Substitute.For<IAppShutdown>());

        await vm.RefreshLocalStateAsync();

        InstallationChoice choice = Assert.Single(vm.InstalledInstallations);
        Assert.True(choice.HasSize);
        Assert.Equal(1.5, double.Parse(choice.SizeText!.Split(' ')[0].Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture));
        Assert.EndsWith(" GB", choice.SizeText, StringComparison.Ordinal);
        Assert.True(choice.HasShaderCache);
        Assert.Equal("Shaders 700 MB", choice.ShaderCacheText);
        Assert.Equal("LarpCity shared", choice.ShaderCacheTooltip);

        // No cache yet: nothing to show for it.
        InstallationChoice fresh = RuntimeText.Describe(new LocalizationResolver(), null, installed, new InstallationDiskUsage(1024, 0, IsShaderCacheShared: true));
        Assert.True(fresh.HasSize);
        Assert.False(fresh.HasShaderCache);
    }

    [Fact]
    public void ErrorReporting_FollowsTheUsersChoiceAndReportsARuntimeCrashWithItsCode()
    {
        LauncherStateStore state = StateWithBundledCatalog();
        IErrorReporter reporter = Substitute.For<IErrorReporter>();
        using ErrorReportingCoordinator coordinator = new(reporter, state, "0.5.0");

        coordinator.Start();
        reporter.Received(1).SetEnabled(false); // not answered yet: nothing is sent

        state.UpdateErrorReportsEnabled(true);
        reporter.Received(1).SetEnabled(true);

        state.UpdateLastCrashAdvice(new CrashAdvice("device_removed", "crash.device_removed", new Dictionary<string, string> { ["exitCode"] = "-1073741819" }, RecommendedFixAction.None));
        reporter.Received(1).ReportRuntimeExit(new RuntimeExitReport(-1073741819, "device_removed"));

        state.UpdateLastCrashAdvice(null); // a clean exit reports nothing
        reporter.Received(1).ReportRuntimeExit(Arg.Any<RuntimeExitReport>());
    }

    [Fact]
    public void SettingsPrivacySwitch_SavesTheChoiceAndShowsWhatIsSent()
    {
        LauncherStateStore state = StateWithBundledCatalog();
        SettingsViewModel settings = new(TemplateResolver(), Substitute.For<ILocaleLoader>(), Substitute.For<IPlatformShell>(), state, new WorkspacePaths(_tempDir, _tempDir));
        Assert.False(settings.ErrorReportsEnabled);
        Assert.Null(state.ErrorReportsEnabled);

        settings.ErrorReportsEnabled = true;
        Assert.True(state.ErrorReportsEnabled);
        settings.ErrorReportsEnabled = false;
        Assert.False(state.ErrorReportsEnabled);

        settings.ToggleErrorReportPreviewCommand.Execute(null);
        Assert.True(settings.IsErrorReportPreviewOpen);
        Assert.Equal(["app_version", "os", "gpu_vendor", "gpu_model", "runtime", "runtime_version", "runtime_channel"], settings.ErrorReportFields.Select(static f => f.Key));
    }

    [Theory]
    [InlineData(512L, "1 KB")]
    [InlineData(5L * 1024 * 1024, "5 MB")]
    [InlineData(2L * 1024 * 1024 * 1024, "2.0 GB")]
    public void RuntimeText_FormatSize_PicksTheUnit(long bytes, string expected)
    {
        Assert.Equal(expected, RuntimeText.FormatSize(new LocalizationResolver("en-US"), bytes));
    }

    /// <summary>A resolver whose package/mode templates echo their arguments, so tests can read what the VM put in them.</summary>
    private static LocalizationResolver TemplateResolver()
    {
        LocalizationResolver resolver = new();
        resolver.LoadCatalogs(
        [
            new LocaleCatalog(
                new LocaleDescriptor("pt-BR", "Português (Brasil)", "Portuguese (Brazil)"),
                new Dictionary<string, string>
                {
                    ["updates.package_line"] = "{asset}",
                    ["updates.mode_update"] = "UPDATE over {base}",
                    ["updates.mode_full"] = "FULL {size}",
                    ["runtime.shader_cache_size"] = "Shaders {size}",
                    ["runtime.shader_cache_shared_tip"] = "{runtime} shared",
                    ["runtime.shader_cache_local_tip"] = "local"
                })
        ]);
        return resolver;
    }

    private LauncherStateStore StateWithBundledCatalog(bool includeNeo = false)
    {
        IRuntimeCatalogService catalog = Substitute.For<IRuntimeCatalogService>();
        List<RuntimeManifest> manifests = [LoadBundledManifest(RuntimeIds.LarpAmd) with { IsDown = false }, LoadBundledManifest(RuntimeIds.LarpCity)];
        if (includeNeo)
        {
            manifests.Insert(1, LoadBundledManifest(RuntimeIds.LarpCityNeo));
        }

        RuntimeCatalogLoadReport report = new(RuntimeCatalog.Create(manifests), []);
        catalog.GetCatalogAsync(Arg.Any<CancellationToken>()).Returns(report);
        catalog.ReloadAsync(Arg.Any<CancellationToken>()).Returns(report);
        return new LauncherStateStore(Substitute.For<IConfigSerializer>(), Substitute.For<IUserSettingsStore>(), new WorkspacePaths(_tempDir, _tempDir), catalog);
    }

    private static RuntimeManifest LoadBundledManifest(string id)
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        Result<RuntimeManifest> parsed = RuntimeManifestParser.Parse(File.ReadAllText(Path.Combine(repoRoot, "runtimes-catalog", $"{id}.json")), isBuiltIn: true);
        Assert.True(parsed.IsSuccess, parsed.Error?.Message);
        return parsed.Value;
    }

    private LocalLarpInstallation ManagedInstallation(string id, string runtimeId, string? channelId) =>
        new(id, id, Path.Combine(_tempDir, id), "larp.exe", Path.Combine(_tempDir, "data"), Path.Combine(_tempDir, "data", "options.ini"), true)
        {
            RuntimeId = runtimeId,
            ChannelId = channelId
        };

    [Fact]
    public async Task PlayViewModel_CarouselAndImportLocalLarp_NavigatesSlidesAndHydratesOptions()
    {
        string extRoot = Path.Combine(_tempDir, "larp-amd-fix-4.2");
        Directory.CreateDirectory(Path.Combine(extRoot, "bin", "shader-replace"));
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

        // No marketing slides: the library holds only titles the user added
        Assert.Empty(playVm.LibraryTitles);
        Assert.False(playVm.HasLibraryTitles);

        await playVm.AddCustomTitleSlideAsync(string.Empty, @"D:\Local\Game\game.exe");
        CarouselSlideItem added = Assert.Single(playVm.LibraryTitles);
        Assert.Equal("Game", added.Title);
        Assert.True(added.IsActive);
        Assert.Equal("Game", playVm.GameTitle);

        // Adding a cover for the same executable updates that entry instead of duplicating it
        await playVm.AddCustomTitleSlideAsync("My Title", @"D:\Local\Game\game.exe");
        Assert.Equal("My Title", Assert.Single(playVm.LibraryTitles).Title);
        Assert.Equal("My Title", playVm.GameTitle);

        playVm.LocalInstallationPathInput = extRoot;
        await playVm.ImportLocalInstallationAsync();

        Assert.NotNull(state.ActiveInstallation);
        Assert.Equal("larp-amd-fix-4.2", state.ActiveInstallation.DisplayName);
        Assert.Equal(ConsoleProfile.SeriesS, state.Profile.Console);
        Assert.Equal(3072, state.Profile.StreamBudgetMb);
        Assert.Contains("runtime.imported_detected", playVm.StatusMessage, StringComparison.Ordinal); // says what detection decided
    }

    [Fact]
    public async Task PlayViewModel_WarnsWhenTheActiveChannelDoesNotFitTheHardware()
    {
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        string bundled = Path.Combine(paths.AppBaseDirectory, "runtimes-catalog");
        Directory.CreateDirectory(bundled);
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        foreach (string file in Directory.GetFiles(Path.Combine(repoRoot, "runtimes-catalog"), "*.json"))
        {
            File.Copy(file, Path.Combine(bundled, Path.GetFileName(file)));
        }

        using ServiceProvider provider = global::LL.App.App.BuildServiceProvider(paths);
        PlayViewModel playVm = provider.GetRequiredService<PlayViewModel>();
        LauncherStateStore state = provider.GetRequiredService<LauncherStateStore>();
        await state.EnsureRuntimeCatalogAsync();

        state.UpdateHardware(new HardwareProfile(HostOs.Windows, "CPU", 16, 32_768, 16_384, "RX 7800 XT", GpuVendor.Amd, GpuArchitecture.AmdRdna3, 16_384, null, null, true));
        await state.ApplyInstallationAsync(ManagedInstallation("larpcity/windows-nvidia/v1.3.0", RuntimeIds.LarpCity, "windows-nvidia"));
        playVm.RefreshDerivedState();

        Assert.True(playVm.HasRuntimeCompatibilityWarning);
        Assert.Contains("runtime.compat_warning_suggest", playVm.RuntimeCompatibilityWarning, StringComparison.Ordinal);

        state.UpdateHardware(new HardwareProfile(HostOs.Windows, "CPU", 16, 32_768, 16_384, "RTX 4080", GpuVendor.Nvidia, GpuArchitecture.Unknown, 16_384, null, null, true));
        playVm.RefreshDerivedState();
        Assert.False(playVm.HasRuntimeCompatibilityWarning);
    }

    [Fact]
    public async Task HomeCarouselAndSidebarAndNotificationsAndAutoFetch_BehaveAsSpecified()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        WorkspacePaths paths = new(repoRoot, Path.Combine(_tempDir, "ws"));
        Directory.CreateDirectory(paths.UserRuntimeCatalogDirectory);
        string onlineLarpAmd = File.ReadAllText(Path.Combine(repoRoot, "runtimes-catalog", "larp-amd.json"))
            .Replace("\"down\": true", "\"down\": false", StringComparison.Ordinal);
        await File.WriteAllTextAsync(Path.Combine(paths.UserRuntimeCatalogDirectory, "larp-amd.json"), onlineLarpAmd);
        ServiceCollection services = new();
        LL.Infrastructure.DependencyInjection.ServiceCollectionExtensions.AddLlServices(services, paths);

        LarpReleaseInfo fakeRelease = new(
            "v2026.12.06-amd-4.6",
            "amd-4.6",
            DateTimeOffset.UtcNow,
            "**Shader recompile: yes**\n### Fixes\n- Fixed `wave_lanes = 32`.",
            [new ReleaseAssetInfo("larp-amd-4.6.zip", 1024, "https://example.invalid/larp-amd-4.6.zip", "sha256:" + new string('a', 64))]);

        ILarpUpdateService updater = Substitute.For<ILarpUpdateService>();
        updater.FetchReleasesAsync(Arg.Any<RuntimeManifest>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Success([fakeRelease]));
        LocalLarpInstallation installedRelease = new("v2026.12.06-amd-4.6", "v2026.12.06-amd-4.6", paths.WorkspaceDirectory, "larp.exe", paths.DataDirectory, Path.Combine(paths.DataDirectory, "options.ini"), true);
        updater.InstallReleaseAsync(Arg.Any<RuntimeInstallRequest>(), Arg.Any<IProgress<double>?>(), Arg.Any<CancellationToken>())
            .Returns(Result<RuntimeInstallOutcome>.Success(new RuntimeInstallOutcome(installedRelease, "larp-amd-4.6.zip", new string('a', 64))));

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
        IRuntimeCatalogSyncService catalogSync = Substitute.For<IRuntimeCatalogSyncService>();
        catalogSync.SyncAsync(Arg.Any<CancellationToken>())
            .Returns(Result<RuntimeCatalogSyncOutcome>.Success(new RuntimeCatalogSyncOutcome(0, 0, [])));
        services.AddSingleton(catalogSync);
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
        MainWindowViewModel mainVm = provider.GetRequiredService<MainWindowViewModel>();
        await mainVm.Settings.ReloadLocalesAsync();
        await mainVm.Play.RefreshInstallationsAsync();
        Assert.Empty(mainVm.Play.Installations);

        Assert.Empty(mainVm.Play.LibraryTitles);
        // No runtime yet: the hero says so first, before the missing title
        Assert.Equal(PlayBlocker.Runtime, mainVm.Play.Blocker);
        Assert.True(mainVm.Play.IsBlockedByRuntime);
        Assert.False(mainVm.Play.IsReady);
        Assert.Contains(UpdatesViewModel.CurrentAppVersion.ToString(3), mainVm.AppVersionTag, StringComparison.Ordinal);

        // Collapsible sidebar toggles & persists
        Assert.False(mainVm.IsSidebarCollapsed);
        mainVm.ToggleSidebar();
        Assert.True(mainVm.IsSidebarCollapsed);
        Assert.Equal(86.0, mainVm.SidebarWidth);

        // Advanced (command line) starts collapsed
        Assert.False(mainVm.Play.IsAdvancedExpanded);
        mainVm.Play.ToggleAdvancedExpanded();
        Assert.True(mainVm.Play.IsAdvancedExpanded);

        // Clicking a notification navigates directly and closes drawer
        mainVm.ToggleNotifications();
        Assert.True(mainVm.IsNotificationsOpen);
        mainVm.ClickNotification(new HomeNotificationItem("Update", PreflightSeverity.Info, LauncherSection.Updates));
        Assert.False(mainVm.IsNotificationsOpen);
        Assert.Equal(LauncherSection.Updates, mainVm.ActiveSection);

        // Auto-fetch updates triggers when navigating to Updates
        await Task.Delay(60);
        Dispatcher.UIThread.RunJobs();
        await updater.Received(1).FetchReleasesAsync(Arg.Any<RuntimeManifest>(), Arg.Any<CancellationToken>());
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
    public void AppCode_EveryLiteralKeyPassedToTranslateOrSetStatusExistsInPtBr()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(repoRoot, "locales", "pt-BR.json")));
        HashSet<string> definedKeys = doc.RootElement.EnumerateObject().Select(static p => p.Name).ToHashSet(StringComparer.Ordinal);

        string[] sources = Directory.GetFiles(Path.Combine(repoRoot, "src", "LL.App"), "*.cs", SearchOption.AllDirectories)
            .Where(static f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
                               !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToArray();
        Assert.NotEmpty(sources);

        List<string> missing = [];
        int checkedKeys = 0;
        foreach (string file in sources)
        {
            foreach (Match match in LiteralKeyRegex().Matches(File.ReadAllText(file)))
            {
                checkedKeys++;
                string key = match.Groups["key"].Value;
                if (!definedKeys.Contains(key))
                {
                    missing.Add($"{Path.GetFileName(file)}: {key}");
                }
            }
        }

        Assert.True(checkedKeys > 50, $"Only {checkedKeys} literal keys found in {sources.Length} files: the pattern no longer matches the code.");
        Assert.True(missing.Count == 0, "Keys used in code but missing from locales/pt-BR.json: " + string.Join(", ", missing));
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

            // A CheckBox label set through Content treats '_' as an access key and hides it (LARP_HDR -> LARPHDR).
            Assert.DoesNotMatch(@"<CheckBox[^>]*Content=""\{loc:Tr", content);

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

    [GeneratedRegex(@"\b(?:Translate|SetStatus)\(\s*""(?<key>[a-z0-9_]+\.[a-z0-9_.]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex LiteralKeyRegex();

    [Fact]
    public async Task UpdatesViewModel_SelfUpdate_StagesThenLaunchesInstallerAndShutsDown()
    {
        LarpReleaseInfo selfRelease = new("v9.9.9", "LL 9.9.9", DateTimeOffset.UtcNow, "notes", []);
        ISelfUpdateService selfUpdater = Substitute.For<ISelfUpdateService>();
        selfUpdater.CheckForUpdateAsync(Arg.Any<Version>(), Arg.Any<CancellationToken>())
            .Returns(Result<LarpReleaseInfo?>.Success(selfRelease));
        selfUpdater.StageUpdateAsync(selfRelease, Arg.Any<IProgress<double>?>(), Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success(@"C:\staged\LL"));
        selfUpdater.LaunchInstaller(@"C:\staged\LL").Returns(Result.Success());

        ILarpUpdateService larpUpdater = Substitute.For<ILarpUpdateService>();
        larpUpdater.FetchReleasesAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Success([]));
        IAppShutdown shutdown = Substitute.For<IAppShutdown>();
        WorkspacePaths paths = new(_tempDir, _tempDir);
        LauncherStateStore state = new(Substitute.For<IConfigSerializer>(), Substitute.For<IUserSettingsStore>(), paths);

        UpdatesViewModel vm = new(larpUpdater, Substitute.For<ILarpRuntimeManager>(), selfUpdater, new LocalizationResolver(), state, shutdown);
        await vm.CheckForUpdatesAsync();
        Assert.False(vm.IsSelfUpdateStaged);

        await vm.StageSelfUpdateAsync();
        Assert.True(vm.IsSelfUpdateStaged);
        Assert.False(vm.IsSelfUpdateDownloading);
        shutdown.DidNotReceive().RequestShutdown();

        vm.InstallStagedSelfUpdate();
        selfUpdater.Received(1).LaunchInstaller(@"C:\staged\LL");
        shutdown.Received(1).RequestShutdown();
    }

    [Fact]
    public async Task UpdatesViewModel_SelfUpdate_InstallerFailureKeepsAppOpen()
    {
        LarpReleaseInfo selfRelease = new("v9.9.9", "LL 9.9.9", DateTimeOffset.UtcNow, "notes", []);
        ISelfUpdateService selfUpdater = Substitute.For<ISelfUpdateService>();
        selfUpdater.CheckForUpdateAsync(Arg.Any<Version>(), Arg.Any<CancellationToken>())
            .Returns(Result<LarpReleaseInfo?>.Success(selfRelease));
        selfUpdater.StageUpdateAsync(selfRelease, Arg.Any<IProgress<double>?>(), Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success("staged"));
        selfUpdater.LaunchInstaller("staged").Returns(Result.Failure("self_update.install_dir_readonly", "read-only folder"));

        ILarpUpdateService larpUpdater = Substitute.For<ILarpUpdateService>();
        larpUpdater.FetchReleasesAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Success([]));
        IAppShutdown shutdown = Substitute.For<IAppShutdown>();
        WorkspacePaths paths = new(_tempDir, _tempDir);
        LauncherStateStore state = new(Substitute.For<IConfigSerializer>(), Substitute.For<IUserSettingsStore>(), paths);

        UpdatesViewModel vm = new(larpUpdater, Substitute.For<ILarpRuntimeManager>(), selfUpdater, new LocalizationResolver(), state, shutdown);
        await vm.CheckForUpdatesAsync();
        await vm.StageSelfUpdateAsync();
        vm.InstallStagedSelfUpdate();

        shutdown.DidNotReceive().RequestShutdown();
        Assert.Contains("updates.self_install_failed", vm.SelfUpdateMessage, StringComparison.Ordinal);
        Assert.True(vm.IsSelfUpdateStaged);
    }

    [Fact]
    public async Task UpdatesViewModel_FailedChecks_SayWhyInsteadOfClaimingUpToDate()
    {
        ILarpUpdateService larpUpdater = Substitute.For<ILarpUpdateService>();
        larpUpdater.FetchReleasesAsync(Arg.Any<RuntimeManifest>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Failure("github.rate_limited", "raw"));
        ISelfUpdateService selfUpdater = Substitute.For<ISelfUpdateService>();
        selfUpdater.CheckForUpdateAsync(Arg.Any<Version>(), Arg.Any<CancellationToken>())
            .Returns(Result<LarpReleaseInfo?>.Failure("github.rate_limited", "raw"));

        UpdatesViewModel vm = new(larpUpdater, Substitute.For<ILarpRuntimeManager>(), selfUpdater, new LocalizationResolver(), StateWithBundledCatalog(), Substitute.For<IAppShutdown>());
        Assert.Contains("updates.self_not_checked", vm.SelfUpdateMessage, StringComparison.Ordinal);

        await vm.CheckForUpdatesAsync();
        Assert.Contains("updates.error_rate_limited", vm.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("updates.self_check_rate_limited", vm.SelfUpdateMessage, StringComparison.Ordinal);
        Assert.False(vm.HasFetchedReleases);

        selfUpdater.CheckForUpdateAsync(Arg.Any<Version>(), Arg.Any<CancellationToken>())
            .Returns(Result<LarpReleaseInfo?>.Failure("github.http_error", "HTTP 500"));
        await vm.CheckForUpdatesAsync();
        Assert.Contains("updates.self_check_failed", vm.SelfUpdateMessage, StringComparison.Ordinal);

        selfUpdater.CheckForUpdateAsync(Arg.Any<Version>(), Arg.Any<CancellationToken>())
            .Returns(Result<LarpReleaseInfo?>.Success(null));
        await vm.CheckForUpdatesAsync();
        Assert.Contains("updates.self_up_to_date", vm.SelfUpdateMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UpdatesViewModel_MarksInstalledAndActiveVersions_AndOnlyOffersActionsThatDoSomething()
    {
        static LarpReleaseInfo Release(string tag, int daysAgo) => new(
            tag, tag, DateTimeOffset.UtcNow.AddDays(-daysAgo), string.Empty,
            [new ReleaseAssetInfo($"larp-amd-{tag}.zip", 1, "https://example.invalid/" + tag, "sha256:" + new string('a', 64))]);

        LarpReleaseInfo newest = Release("amd-4.7", 1);
        LarpReleaseInfo current = Release("amd-4.6", 5);
        LarpReleaseInfo older = Release("amd-4.5", 9);
        static LocalLarpInstallation Installed(string tag) => new(
            "larp-amd/" + tag, tag, "C:/ll/runtimes/larp-amd/" + tag, "C:/ll/runtimes/larp-amd/" + tag + "/bin/larp.exe",
            "C:/ll/data", "C:/ll/data/options.ini", IsManaged: true, RuntimeId: RuntimeIds.LarpAmd, ChannelId: "windows-amd");

        LocalLarpInstallation installedCurrent = Installed("amd-4.6");
        LocalLarpInstallation installedOlder = Installed("amd-4.5");
        LocalLarpInstallation active = installedCurrent;

        ILarpUpdateService larpUpdater = Substitute.For<ILarpUpdateService>();
        larpUpdater.FetchReleasesAsync(Arg.Any<RuntimeManifest>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Success([newest, current, older]));
        ILarpRuntimeManager runtimeManager = Substitute.For<ILarpRuntimeManager>();
        runtimeManager.GetInstallationsAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LocalLarpInstallation>>.Success([installedCurrent, installedOlder]));
        runtimeManager.GetActiveInstallationAsync(Arg.Any<CancellationToken>())
            .Returns(_ => Result<LocalLarpInstallation?>.Success(active));
        runtimeManager.ActivateTagAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                active = call.Arg<string>() == installedOlder.Id ? installedOlder : installedCurrent;
                return Result.Success();
            });

        UpdatesViewModel vm = new(larpUpdater, runtimeManager, Substitute.For<ISelfUpdateService>(), new LocalizationResolver(), StateWithBundledCatalog(), Substitute.For<IAppShutdown>());
        await vm.RefreshLocalStateAsync();
        vm.SelectedRuntime = vm.RuntimeOptions.Single(o => o.Manifest.Id == RuntimeIds.LarpAmd);
        await vm.CheckForUpdatesAsync();

        // Installed list: one row "in use", the other offers "Usar"
        Assert.Equal(2, vm.InstalledRows.Count);
        Assert.True(vm.InstalledRows.Single(r => r.Choice.Installation.Id == installedCurrent.Id).IsActive);
        Assert.True(vm.InstalledRows.Single(r => r.Choice.Installation.Id == installedOlder.Id).CanUse);

        // Release list: newest is "latest" and installable; idle "ready" text is not shown as an action status
        Assert.Equal(["amd-4.7", "amd-4.6", "amd-4.5"], vm.ReleaseItems.Select(r => r.TagName));
        Assert.True(vm.ReleaseItems[0].IsLatest);
        Assert.False(vm.ReleaseItems[0].IsInstalled);
        Assert.True(vm.ReleaseItems[1].IsActive);
        Assert.False(vm.ReleaseItems[1].ShowInstalled);
        Assert.True(vm.ReleaseItems[2].ShowInstalled);
        Assert.Same(newest, vm.SelectedRelease);
        Assert.True(vm.CanInstallSelected);
        Assert.False(vm.CanUseSelectedRelease);
        Assert.False(vm.HasActionStatus);
        Assert.Contains("updates.install_tag", vm.InstallButtonText, StringComparison.Ordinal);

        // The version in use: nothing to install and nothing to switch to
        vm.SelectedReleaseItem = vm.ReleaseItems[1];
        Assert.Same(current, vm.SelectedRelease);
        Assert.False(vm.CanInstallSelected);
        Assert.False(vm.CanUseSelectedRelease);
        Assert.True(vm.IsSelectedReleaseActive);
        Assert.Contains("updates.already_installed", vm.InstallButtonText, StringComparison.Ordinal);

        // Installed but not in use: no reinstall, one click to switch
        vm.SelectedReleaseItem = vm.ReleaseItems[2];
        Assert.False(vm.CanInstallSelected);
        Assert.True(vm.CanUseSelectedRelease);
        await vm.UseSelectedReleaseAsync();
        await runtimeManager.Received(1).ActivateTagAsync(installedOlder.Id, Arg.Any<CancellationToken>());
        Assert.True(vm.InstalledRows.Single(r => r.Choice.Installation.Id == installedOlder.Id).IsActive);
        Assert.True(vm.ReleaseItems.Single(r => r.TagName == "amd-4.5").IsActive);
        Assert.True(vm.IsActionStatusSuccess);
        Assert.False(vm.IsActionStatusError);

        // Using the row already in use does nothing
        await vm.UseInstallationAsync(vm.InstalledRows.Single(r => r.IsActive));
        await runtimeManager.Received(1).ActivateTagAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());

        // A failed fetch keeps the old list and shows a list notice, never an action error
        larpUpdater.FetchReleasesAsync(Arg.Any<RuntimeManifest>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Failure("github.offline", "GitHub offline"));
        await vm.CheckForUpdatesAsync();
        Assert.True(vm.HasListNotice);
        Assert.False(vm.HasActionStatus);
    }

    [Fact]
    public async Task UpdatesViewModel_SwitchingRuntimeFetchesItsReleasesAndExplainsRcOnlyChannels()
    {
        // LarpCity's Arc channel has only RCs (v1.3.1-arc-rc.3); v1.3.0 ships NVIDIA, AMD and Linux packages.
        LarpReleaseInfo stable = new(
            "v1.3.0", "1.3.0", DateTimeOffset.UtcNow.AddDays(-3), string.Empty,
            [
                new ReleaseAssetInfo("larp-v1.3.0-windows-FULL.zip", 1, "https://example.invalid/n", "sha256:" + new string('a', 64)),
                new ReleaseAssetInfo("larp-v1.3.0-amd-windows-amd-FULL.zip", 1, "https://example.invalid/a", "sha256:" + new string('b', 64)),
                new ReleaseAssetInfo("larp-v1.3.0-linux-linux-FULL.zip", 1, "https://example.invalid/l", "sha256:" + new string('c', 64))
            ]);
        LarpReleaseInfo arcRc = new(
            "v1.3.1-arc-rc.3", "Arc RC", DateTimeOffset.UtcNow, string.Empty,
            [new ReleaseAssetInfo("larp-v1.3.1-arc-rc.3-windows-arc-FULL.zip", 1, "https://example.invalid/r", "sha256:" + new string('e', 64))],
            IsPrerelease: true);

        ILarpUpdateService larpUpdater = Substitute.For<ILarpUpdateService>();
        larpUpdater.FetchReleasesAsync(Arg.Any<RuntimeManifest>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<RuntimeManifest>().Id == RuntimeIds.LarpCity
                ? Result<IReadOnlyList<LarpReleaseInfo>>.Success([arcRc, stable])
                : Result<IReadOnlyList<LarpReleaseInfo>>.Success([]));

        ILarpRuntimeManager runtimeManager = Substitute.For<ILarpRuntimeManager>();
        runtimeManager.GetInstallationsAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LocalLarpInstallation>>.Success([]));
        UpdatesViewModel vm = new(larpUpdater, runtimeManager, Substitute.For<ISelfUpdateService>(), new LocalizationResolver(), StateWithBundledCatalog(), Substitute.For<IAppShutdown>());
        await vm.RefreshLocalStateAsync();
        vm.SelectedRuntime = vm.RuntimeOptions.Single(o => o.Manifest.Id == RuntimeIds.LarpAmd);
        await vm.CheckForUpdatesAsync();

        vm.SelectedRuntime = vm.RuntimeOptions.Single(o => o.Manifest.Id == RuntimeIds.LarpCity);
        for (int i = 0; i < 50 && (vm.IsBusy || !vm.HasFetchedReleases); i++)
        {
            await Task.Delay(20);
        }

        await larpUpdater.Received(1).FetchReleasesAsync(Arg.Is<RuntimeManifest>(m => m.Id == RuntimeIds.LarpCity), Arg.Any<CancellationToken>());
        Assert.True(vm.HasFetchedReleases);

        vm.SelectedChannel = vm.ChannelOptions.Single(o => o.Channel?.Id == "windows-nvidia");
        Assert.Equal(["v1.3.0"], vm.AvailableReleases.Select(r => r.TagName));
        Assert.Contains("updates.status_ready", vm.StatusMessage, StringComparison.Ordinal);

        vm.SelectedChannel = vm.ChannelOptions.Single(o => o.Channel?.Id == "windows-arc");
        Assert.Empty(vm.AvailableReleases);
        Assert.Contains("updates.status_only_prereleases", vm.StatusMessage, StringComparison.Ordinal);

        vm.IncludePrereleases = true;
        Assert.Equal(["v1.3.1-arc-rc.3"], vm.AvailableReleases.Select(r => r.TagName));
        Assert.Contains("updates.status_ready", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UpdatesViewModel_LanguageSwitch_RetranslatesStatusButKeepsRawErrors()
    {
        LocalizationResolver resolver = new();
        resolver.LoadCatalogs(
        [
            new LocaleCatalog(
                new LocaleDescriptor("pt-BR", "Português (Brasil)", "Portuguese (Brazil)"),
                new Dictionary<string, string> { ["updates.status_ready"] = "Pronto", ["updates.status_fetching"] = "Consultando" }),
            new LocaleCatalog(
                new LocaleDescriptor("en-US", "English (United States)", "English (United States)"),
                new Dictionary<string, string> { ["updates.status_ready"] = "Ready", ["updates.status_fetching"] = "Fetching" })
        ]);
        ILarpUpdateService larpUpdater = Substitute.For<ILarpUpdateService>();
        larpUpdater.FetchReleasesAsync(Arg.Any<RuntimeManifest>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Failure("github.offline", "GitHub offline"));
        LauncherStateStore state = StateWithBundledCatalog();

        UpdatesViewModel vm = new(larpUpdater, Substitute.For<ILarpRuntimeManager>(), Substitute.For<ISelfUpdateService>(), resolver, state, Substitute.For<IAppShutdown>());
        Assert.Equal("Pronto", vm.StatusMessage);

        resolver.SetLocale("en-US");
        Assert.Equal("Ready", vm.StatusMessage);

        await vm.CheckForUpdatesAsync();
        Assert.Equal("GitHub offline", vm.StatusMessage);
        resolver.SetLocale("pt-BR");
        Assert.Equal("GitHub offline", vm.StatusMessage);
    }

    private FirstRunWizardViewModel CreateWizard(
        ILarpUpdateService larpUpdater,
        ILarpRuntimeManager runtimeManager,
        LauncherStateStore state,
        IHardwareDetector? hardwareDetector = null)
    {
        UpdatesViewModel updates = new(
            larpUpdater,
            runtimeManager,
            Substitute.For<ISelfUpdateService>(),
            new LocalizationResolver(),
            state,
            Substitute.For<IAppShutdown>());

        return new FirstRunWizardViewModel(
            larpUpdater,
            runtimeManager,
            hardwareDetector ?? Substitute.For<IHardwareDetector>(),
            new SmartPresetEngine(),
            new LocalizationResolver(),
            state,
            updates);
    }

    private static HardwareProfile SampleHardware() => new(
        HostOs.Windows, "Ryzen 7", 16, 32_768, 16_384, "RX 7800 XT",
        GpuVendor.Amd, GpuArchitecture.AmdRdna3, 16_384, "24.12.1", "0x747E", true);

    [Fact]
    public async Task FirstRunWizard_FullFlow_SetsGameFolderInstallsLatestAndAppliesRecommendation()
    {
        string gameDir = Path.Combine(_tempDir, "game");
        Directory.CreateDirectory(gameDir);
        await File.WriteAllTextAsync(Path.Combine(gameDir, LarpConfigMapper.TitleExecutableName), "title");

        LarpReleaseInfo older = new("amd-4.5", "4.5", DateTimeOffset.UtcNow.AddDays(-20), "", []);
        LarpReleaseInfo latest = new("amd-4.6", "4.6", DateTimeOffset.UtcNow.AddDays(-1), "", []);
        ILarpUpdateService larpUpdater = Substitute.For<ILarpUpdateService>();
        larpUpdater.FetchReleasesAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Success([older, latest]));
        larpUpdater.InstallReleaseAsync(latest, Arg.Any<IProgress<double>?>(), Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success("runtimes/larp/amd-4.6"));

        ILarpRuntimeManager runtimeManager = Substitute.For<ILarpRuntimeManager>();
        runtimeManager.GetInstalledTagsAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<string>>.Success(["amd-4.5"]));

        IHardwareDetector detector = Substitute.For<IHardwareDetector>();
        detector.DetectAsync(Arg.Any<CancellationToken>()).Returns(Result<HardwareProfile>.Success(SampleHardware()));

        WorkspacePaths paths = new(_tempDir, _tempDir);
        IUserSettingsStore settingsStore = Substitute.For<IUserSettingsStore>();
        LauncherStateStore state = new(Substitute.For<IConfigSerializer>(), settingsStore, paths);
        FirstRunWizardViewModel wizard = CreateWizard(larpUpdater, runtimeManager, state, detector);

        wizard.Open();
        Assert.True(wizard.IsOpen);
        Assert.True(wizard.IsGameStep);
        Assert.False(wizard.ConfirmGameFolderCommand.CanExecute(null));

        wizard.GameFolderPath = Path.Combine(_tempDir, "missing");
        Assert.False(wizard.IsGameFolderValid);
        wizard.GameFolderPath = gameDir;
        Assert.True(wizard.IsGameFolderValid);

        await wizard.ConfirmGameFolderAsync();
        Assert.Equal(gameDir, state.GameExecutablePath);
        Assert.True(wizard.IsLarpStep);
        Assert.Equal(2, wizard.Releases.Count);
        Assert.Equal("amd-4.6", wizard.SelectedRelease?.Release.TagName);
        Assert.True(wizard.SelectedRelease?.IsRecommended);
        Assert.True(wizard.Releases.Single(r => r.Release.TagName == "amd-4.5").IsInstalled);

        await wizard.ConfirmReleaseAsync();
        await larpUpdater.Received(1).InstallReleaseAsync(latest, Arg.Any<IProgress<double>?>(), Arg.Any<CancellationToken>());
        Assert.True(wizard.IsSettingsStep);
        Assert.True(wizard.HasRecommendation);
        Assert.NotEmpty(wizard.RecommendedRows);
        Assert.NotNull(state.Hardware);

        LaunchProfile expected = new SmartPresetEngine().RecommendProfile(SampleHardware(), LaunchProfile.Default);
        await wizard.ApplyRecommendedAndFinishAsync();
        Assert.Equal(expected, state.Profile);
        Assert.False(wizard.IsOpen);
        Assert.True(state.FirstRunWizardCompleted);
    }

    [Fact]
    public async Task FirstRunWizard_InstalledReleaseIsActivatedAndCloseKeepsProfile()
    {
        LarpReleaseInfo latest = new("amd-4.6", "4.6", DateTimeOffset.UtcNow, "", []);
        ILarpUpdateService larpUpdater = Substitute.For<ILarpUpdateService>();
        larpUpdater.FetchReleasesAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Success([latest]));
        ILarpRuntimeManager runtimeManager = Substitute.For<ILarpRuntimeManager>();
        runtimeManager.GetInstalledTagsAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<string>>.Success(["amd-4.6"]));
        runtimeManager.ActivateTagAsync("amd-4.6", Arg.Any<CancellationToken>()).Returns(Result.Success());

        WorkspacePaths paths = new(_tempDir, _tempDir);
        LauncherStateStore state = new(Substitute.For<IConfigSerializer>(), Substitute.For<IUserSettingsStore>(), paths);
        FirstRunWizardViewModel wizard = CreateWizard(larpUpdater, runtimeManager, state);

        wizard.Open();
        await wizard.SkipStepAsync();
        Assert.True(wizard.IsLarpStep);
        Assert.Equal(string.Empty, state.GameExecutablePath);
        Assert.True(wizard.SelectedRelease?.IsInstalled);

        await wizard.ConfirmReleaseAsync();
        await runtimeManager.Received(1).ActivateTagAsync("amd-4.6", Arg.Any<CancellationToken>());
        await larpUpdater.DidNotReceive().InstallReleaseAsync(Arg.Any<LarpReleaseInfo>(), Arg.Any<IProgress<double>?>(), Arg.Any<CancellationToken>());
        Assert.True(wizard.IsSettingsStep);

        // No hardware detected: nothing to apply, but closing still finishes the wizard for good.
        Assert.False(wizard.HasRecommendation);
        LaunchProfile before = state.Profile;
        wizard.Close();
        Assert.False(wizard.IsOpen);
        Assert.Same(before, state.Profile);
        Assert.True(state.FirstRunWizardCompleted);
    }

    [Fact]
    public async Task MainWindow_FirstRunWizard_OpensFromSettingsAndCloseMarksCompleted()
    {
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        using ServiceProvider provider = global::LL.App.App.BuildServiceProvider(paths);
        MainWindowViewModel mainVm = provider.GetRequiredService<MainWindowViewModel>();
        Assert.False(mainVm.Wizard.IsOpen);

        mainVm.Settings.OpenSetupWizard();
        Assert.True(mainVm.Wizard.IsOpen);
        mainVm.Wizard.Close();
        LauncherStateStore state = provider.GetRequiredService<LauncherStateStore>();
        Assert.True(state.FirstRunWizardCompleted);
        await state.SaveUserSettingsAsync();
    }
}
