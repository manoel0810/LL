using LL.App.Services;
using LL.App.ViewModels;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Localization;
using LL.Core.Maintenance;
using LL.Core.Saves;
using LL.Infrastructure.Configuration;
using LL.Infrastructure.Maintenance;
using LL.Infrastructure.Saves;
using LL.Infrastructure.System;
using NSubstitute;
using Xunit;

namespace LL.Tests.Maintenance;

public sealed class WorkspaceResetTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "ll-reset-" + Guid.NewGuid().ToString("N"));
    private readonly WorkspacePaths _paths;

    public WorkspaceResetTests()
    {
        _paths = new WorkspacePaths(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("backups", ResetDecision.Keep)]
    [InlineData("backups/saves/saves-x.zip", ResetDecision.Keep)]
    [InlineData("data", ResetDecision.Descend)]
    [InlineData("data/7952987A", ResetDecision.Descend)]
    [InlineData("data/7952987A/saves/0009000000000001/x.sav", ResetDecision.Keep)]
    [InlineData("data\\7952987a\\storage\\cloudpers", ResetDecision.Keep)]
    [InlineData("data/7952987A/settings.ini", ResetDecision.Remove)]
    [InlineData("data/7952987A/title-values.ini", ResetDecision.Remove)]
    [InlineData("data/7952987A/temp", ResetDecision.Remove)]
    [InlineData("data/options.ini", ResetDecision.Remove)]
    [InlineData("data/cache", ResetDecision.Remove)]
    [InlineData("data-runtimes", ResetDecision.Descend)]
    [InlineData("data-runtimes/larpcity-neo", ResetDecision.Descend)]
    [InlineData("data-runtimes/larpcity-neo/7952987A/saves", ResetDecision.Keep)]
    [InlineData("data-runtimes/larpcity-neo/7952987A/settings.ini", ResetDecision.Remove)]
    [InlineData("config/larp-amd/amd-4.7.1/options.ini", ResetDecision.Remove)]
    [InlineData("runtimes", ResetDecision.Remove)]
    [InlineData("cache", ResetDecision.Remove)]
    [InlineData("launcher-settings.json", ResetDecision.Remove)]
    [InlineData("data/../backups", ResetDecision.Remove)]
    [InlineData("", ResetDecision.Remove)]
    public void Decide_KeepsOnlySavesAndBackups(string path, ResetDecision expected) =>
        Assert.Equal(expected, WorkspaceReset.Decide(path));

    [Fact]
    public void Marker_RoundTrips_AndRejectsGarbage()
    {
        WorkspaceResetRequest request = new(1234, DateTimeOffset.UnixEpoch);
        Assert.Equal(request, WorkspaceReset.Deserialize(WorkspaceReset.Serialize(request)).Value);
        Assert.True(WorkspaceReset.Deserialize("{not json").IsFailure);
        Assert.True(WorkspaceReset.Deserialize("").IsFailure);
    }

    [Fact]
    public async Task Reset_RemovesEverythingButSavesAndBackups_OnlyWhenRequested()
    {
        string ws = _paths.WorkspaceDirectory;
        string[] kept =
        [
            "data/7952987A/saves/0009000000000001/slot.sav",
            "data/7952987A/storage/cloudpers/p.bin",
            "data-runtimes/larpcity-neo/7952987A/saves/s.sav",
            "backups/saves/old.zip"
        ];
        string[] removed =
        [
            "data/7952987A/settings.ini",
            "data/7952987A/temp/t.tmp",
            "data/options.ini",
            "data/cache/shader.bin",
            "data-runtimes/larpcity-neo/7952987A/settings.ini",
            "config/larp-amd/amd-4.7.1/options.ini",
            "runtimes/larp-amd/amd-4.7.1/bin/launch2.ps1",
            "cache/larp-amd/x.bin",
            "logs/launch.log",
            "launcher-settings.json",
            "library.json"
        ];
        foreach (string file in kept.Concat(removed))
        {
            string full = Path.Combine(ws, file);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, file);
        }

        // Nothing pending: nothing happens.
        Assert.Null(WorkspaceResetService.RunPending(_paths, TimeSpan.Zero));
        Assert.True(File.Exists(Path.Combine(ws, "library.json")));

        WorkspaceResetService service = new(_paths, new ZipSaveBackupService(_paths));
        Assert.True((await service.RequestAsync()).IsSuccess);
        Assert.Contains(Directory.GetFiles(_paths.SaveBackupsDirectory), f => f.EndsWith("-auto.zip", StringComparison.Ordinal));

        List<WorkspaceResetProgress> reports = [];
        WorkspaceResetOutcome? outcome = WorkspaceResetService.RunPending(_paths, TimeSpan.Zero, new SyncProgress(reports.Add));

        Assert.NotNull(outcome);
        Assert.Empty(outcome.NotRemoved);
        Assert.Equal(WorkspaceResetPhase.WaitingForPrevious, reports[0].Phase);
        Assert.Equal(WorkspaceResetPhase.Done, reports[^1].Phase);
        Assert.Equal(100, reports[^1].Percent);
        Assert.False(Directory.Exists(Path.Combine(ws, WorkspaceReset.TrashFolderName)));
        Assert.All(kept, f => Assert.True(File.Exists(Path.Combine(ws, f)), f));
        Assert.All(removed, f => Assert.False(File.Exists(Path.Combine(ws, f)), f));
        Assert.False(Directory.Exists(Path.Combine(ws, "runtimes")));
        Assert.False(Directory.Exists(Path.Combine(ws, "config")));
        Assert.False(File.Exists(Path.Combine(ws, WorkspaceReset.MarkerFileName)));
        Assert.True(File.Exists(Path.Combine(_paths.LogsDirectory, WorkspaceReset.ReportFileName)));

        // The marker is gone: a second start does nothing.
        Assert.Null(WorkspaceResetService.RunPending(_paths, TimeSpan.Zero));
    }

    [Fact]
    public async Task AResetCutShort_FinishesAtTheNextStart()
    {
        string ws = _paths.WorkspaceDirectory;
        string trashed = Path.Combine(ws, WorkspaceReset.TrashFolderName, "abc", "runtimes", "x.bin");
        string save = Path.Combine(ws, "data", "7952987A", "saves", "s.sav");
        foreach (string file in new[] { trashed, save })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, "x");
        }

        await File.WriteAllTextAsync(Path.Combine(ws, WorkspaceReset.MarkerFileName),
            WorkspaceReset.Serialize(new WorkspaceResetRequest(Environment.ProcessId, DateTimeOffset.UtcNow)));

        Assert.NotNull(WorkspaceResetService.RunPending(_paths, TimeSpan.Zero));
        Assert.False(Directory.Exists(Path.Combine(ws, WorkspaceReset.TrashFolderName)));
        Assert.True(File.Exists(save));
        Assert.False(WorkspaceResetService.IsPending(_paths));
    }

    [Fact]
    public void Progress_PercentIsClamped_AndZeroWithoutATotal()
    {
        Assert.Equal(0, new WorkspaceResetProgress(WorkspaceResetPhase.Removing, 5, 0).Percent);
        Assert.Equal(50, new WorkspaceResetProgress(WorkspaceResetPhase.Removing, 5, 10).Percent);
        Assert.Equal(100, new WorkspaceResetProgress(WorkspaceResetPhase.Removing, 12, 10).Percent);
    }

    private sealed class SyncProgress(Action<WorkspaceResetProgress> report) : IProgress<WorkspaceResetProgress>
    {
        public void Report(WorkspaceResetProgress value) => report(value);
    }

    [Fact]
    public async Task Reset_NeverCleansAWorkspaceThatHoldsLlItself()
    {
        WorkspacePaths inside = new(Path.Combine(_tempDir, "ws", "app"), Path.Combine(_tempDir, "ws"));
        Directory.CreateDirectory(inside.AppBaseDirectory);
        await File.WriteAllTextAsync(Path.Combine(inside.AppBaseDirectory, "LL.App.dll"), "x");
        await File.WriteAllTextAsync(Path.Combine(inside.WorkspaceDirectory, WorkspaceReset.MarkerFileName),
            WorkspaceReset.Serialize(new WorkspaceResetRequest(Environment.ProcessId, DateTimeOffset.UtcNow)));

        WorkspaceResetOutcome? outcome = WorkspaceResetService.RunPending(inside, TimeSpan.Zero);

        Assert.NotNull(outcome);
        Assert.Equal(0, outcome.Removed);
        Assert.True(File.Exists(Path.Combine(inside.AppBaseDirectory, "LL.App.dll")));
        Assert.False(File.Exists(Path.Combine(inside.WorkspaceDirectory, WorkspaceReset.MarkerFileName)));
    }

    [Fact]
    public void BeforeResetBackups_AreNamedAsAutomatic() =>
        Assert.NotEqual(SaveBackupKind.Manual, SaveBackupKind.BeforeReset);
}

public sealed class SettingsResetDialogTests
{
    [Fact]
    public async Task ResetButton_NeedsTheAcknowledgement_AndAStoppedGame_ThenRestartsLl()
    {
        WorkspacePaths paths = new(Path.Combine(Path.GetTempPath(), "ll-reset-vm-app"), Path.Combine(Path.GetTempPath(), "ll-reset-vm-" + Guid.NewGuid().ToString("N")));
        LauncherStateStore state = new(new FileConfigSerializer(), Substitute.For<IUserSettingsStore>(), paths);
        IWorkspaceResetService reset = Substitute.For<IWorkspaceResetService>();
        reset.RequestAsync(Arg.Any<CancellationToken>()).Returns(Result.Success());
        reset.StartNewInstance().Returns(Result.Success());
        IAppShutdown shutdown = Substitute.For<IAppShutdown>();
        SettingsViewModel vm = new(
            Substitute.For<ILocalizationService>(), Substitute.For<ILocaleLoader>(), Substitute.For<IPlatformShell>(),
            state, paths, reset, shutdown);

        vm.OpenResetDialogCommand.Execute(null);
        Assert.True(vm.IsResetDialogOpen);
        Assert.False(vm.ConfirmResetCommand.CanExecute(null));

        vm.ResetUnderstood = true;
        state.IsGameRunning = true;
        Assert.True(vm.IsResetBlockedByGame);
        Assert.False(vm.ConfirmResetCommand.CanExecute(null));

        state.IsGameRunning = false;
        Assert.True(vm.ConfirmResetCommand.CanExecute(null));
        await vm.ConfirmResetCommand.ExecuteAsync(null);

        await reset.Received(1).RequestAsync(Arg.Any<CancellationToken>());
        reset.Received(1).StartNewInstance();
        shutdown.Received(1).RequestShutdown();
    }

    [Fact]
    public async Task AFailedBackup_DeletesNothing_AndKeepsLlOpen()
    {
        WorkspacePaths paths = new(Path.Combine(Path.GetTempPath(), "ll-reset-vm-app"), Path.Combine(Path.GetTempPath(), "ll-reset-vm-" + Guid.NewGuid().ToString("N")));
        LauncherStateStore state = new(new FileConfigSerializer(), Substitute.For<IUserSettingsStore>(), paths);
        IWorkspaceResetService reset = Substitute.For<IWorkspaceResetService>();
        reset.RequestAsync(Arg.Any<CancellationToken>()).Returns(Result.Failure("backup.create_failed", "disk full"));
        IAppShutdown shutdown = Substitute.For<IAppShutdown>();
        SettingsViewModel vm = new(
            Substitute.For<ILocalizationService>(), Substitute.For<ILocaleLoader>(), Substitute.For<IPlatformShell>(),
            state, paths, reset, shutdown);

        vm.OpenResetDialogCommand.Execute(null);
        vm.ResetUnderstood = true;
        await vm.ConfirmResetCommand.ExecuteAsync(null);

        reset.DidNotReceive().StartNewInstance();
        shutdown.DidNotReceive().RequestShutdown();
        Assert.True(vm.IsResetDialogOpen);
    }
}
