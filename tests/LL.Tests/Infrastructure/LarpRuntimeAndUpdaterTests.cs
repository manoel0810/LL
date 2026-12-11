using System.IO.Compression;
using System.Text;
using LL.Core.Common;
using LL.Core.Updates;
using LL.Infrastructure.System;
using LL.Infrastructure.Updates;
using NSubstitute;
using Xunit;

namespace LL.Tests.Infrastructure;

public sealed class LarpRuntimeAndUpdaterTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ll-upd-test-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task InstallReleaseAsync_PreservesUserDataDirectoryAndSupportsRollback()
    {
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        Directory.CreateDirectory(paths.DataDirectory);
        string saveFile = Path.Combine(paths.DataDirectory, "savegame.dat");
        await File.WriteAllTextAsync(saveFile, "MY_IMPORTANT_SAVE");

        string zipSource45 = await CreateSampleRuntimeZipAsync("larp-4.5.zip", "4.5");
        string zipSource46 = await CreateSampleRuntimeZipAsync("larp-4.6.zip", "4.6");
        string sha46 = await ComputeSha256Async(zipSource46);

        IGitHubReleaseClient client = Substitute.For<IGitHubReleaseClient>();
        client.DownloadFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<double>?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                string url = call.ArgAt<string>(0);
                string dest = call.ArgAt<string>(1);
                string src = url.Contains("4.5", StringComparison.Ordinal) ? zipSource45 : zipSource46;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(src, dest, overwrite: true);
                return Task.FromResult(Result.Success());
            });

        LarpRuntimeManager runtimeManager = new(paths);
        LarpUpdateService updater = new(client, runtimeManager, paths);

        LarpReleaseInfo rel45 = new("amd-4.5", "4.5", DateTimeOffset.UtcNow, "", [new ReleaseAssetInfo("larp-4.5.zip", 10, "https://example.invalid/4.5.zip")]);
        LarpReleaseInfo rel46 = new("amd-4.6", "4.6", DateTimeOffset.UtcNow, "", [new ReleaseAssetInfo("larp-4.6.zip", 10, "https://example.invalid/4.6.zip", sha46)]);

        Result<string> res45 = await updater.InstallReleaseAsync(rel45);
        Result<string> res46 = await updater.InstallReleaseAsync(rel46);

        Assert.True(res45.IsSuccess);
        Assert.True(res46.IsSuccess);
        Assert.Equal("amd-4.6", (await runtimeManager.GetActiveTagAsync()).Value);
        Assert.Equal("MY_IMPORTANT_SAVE", await File.ReadAllTextAsync(saveFile));

        // 1-click rollback to amd-4.5
        Result rollback = await runtimeManager.ActivateTagAsync("amd-4.5");
        Assert.True(rollback.IsSuccess);
        Assert.Equal("amd-4.5", (await runtimeManager.GetActiveTagAsync()).Value);
        Assert.Equal(2, (await runtimeManager.GetInstalledTagsAsync()).Value.Count);
        Assert.NotNull(runtimeManager.ResolveExecutablePath("amd-4.5"));
    }

    [Fact]
    public async Task InstallReleaseAsync_BadSha256_FailsWithoutInstalling()
    {
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        string zipSource = await CreateSampleRuntimeZipAsync("bad.zip", "4.6");

        IGitHubReleaseClient client = Substitute.For<IGitHubReleaseClient>();
        client.DownloadFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<double>?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                string dest = call.ArgAt<string>(1);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(zipSource, dest, overwrite: true);
                return Task.FromResult(Result.Success());
            });

        LarpRuntimeManager runtimeManager = new(paths);
        LarpUpdateService updater = new(client, runtimeManager, paths);
        LarpReleaseInfo release = new("amd-bad", "Bad", DateTimeOffset.UtcNow, "", [new ReleaseAssetInfo("bad.zip", 10, "https://example.invalid/bad.zip", new string('f', 64))]);

        Result<string> res = await updater.InstallReleaseAsync(release);

        Assert.True(res.IsFailure);
        Assert.Equal("update.checksum_mismatch", res.Error?.Code);
        Assert.Empty((await runtimeManager.GetInstalledTagsAsync()).Value);
    }

    [Fact]
    public async Task SelfUpdateService_CheckAndStage_MatchesCurrentPlatformAssetAndVerifiesSha()
    {
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        string rid = SelfUpdateService.ResolveCurrentRidToken();
        string assetName = $"LL-1.2.0-{rid}.zip";
        string sampleZip = await CreateSampleRuntimeZipAsync(assetName, "1.2.0");
        string sha = await ComputeSha256Async(sampleZip);

        LarpReleaseInfo latest = new(
            "v1.2.0",
            "LL 1.2.0",
            DateTimeOffset.UtcNow,
            "Release notes",
            [
                new ReleaseAssetInfo(assetName, 100, $"https://example.invalid/{assetName}"),
                new ReleaseAssetInfo($"{assetName}.sha256", 64, $"https://example.invalid/{assetName}.sha256")
            ]);

        IGitHubReleaseClient client = Substitute.For<IGitHubReleaseClient>();
        client.FetchReleasesAsync("manoel0810", "LL", Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Success([latest]));
        client.DownloadFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<double>?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                string dest = call.ArgAt<string>(1);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(sampleZip, dest, overwrite: true);
                return Task.FromResult(Result.Success());
            });
        client.DownloadTextAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success($"{sha}  {assetName}"));

        SelfUpdateService selfUpdater = new(client, paths);
        Result<LarpReleaseInfo?> checkResult = await selfUpdater.CheckForUpdateAsync(new Version(1, 0, 0));

        Assert.True(checkResult.IsSuccess);
        Assert.NotNull(checkResult.Value);
        Assert.Equal("v1.2.0", checkResult.Value.TagName);

        Result<string> stageResult = await selfUpdater.StageUpdateAsync(checkResult.Value);
        Assert.True(stageResult.IsSuccess, stageResult.Error?.Message);
        Assert.True(Directory.Exists(stageResult.Value));
        Assert.StartsWith(paths.SelfUpdateStagingDirectory, stageResult.Value, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SelfUpdateService_Stage_FailsWithoutChecksum()
    {
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        string assetName = $"LL-1.2.0-{SelfUpdateService.ResolveCurrentRidToken()}.zip";
        string sampleZip = await CreateSampleRuntimeZipAsync(assetName, "1.2.0");
        LarpReleaseInfo release = new("v1.2.0", "LL 1.2.0", DateTimeOffset.UtcNow, "", [new ReleaseAssetInfo(assetName, 100, "https://example.invalid/a.zip")]);

        IGitHubReleaseClient client = Substitute.For<IGitHubReleaseClient>();
        client.DownloadFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<double>?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                File.Copy(sampleZip, call.ArgAt<string>(1), overwrite: true);
                return Task.FromResult(Result.Success());
            });

        Result<string> result = await new SelfUpdateService(client, paths).StageUpdateAsync(release);

        Assert.True(result.IsFailure);
        Assert.Equal("self_update.checksum_missing", result.Error!.Code);
    }

    [Fact]
    public void SelfUpdateService_ResolvePayloadRoot_UnwrapsSingleTopLevelFolder()
    {
        string unpacked = Path.Combine(_tempDir, "unpacked");
        string inner = Path.Combine(unpacked, "LL-1.2.0-win-x64");
        Directory.CreateDirectory(Path.Combine(inner, "locales"));
        File.WriteAllText(Path.Combine(inner, "LL.App.exe"), "x");

        Assert.Equal(inner, SelfUpdateService.ResolvePayloadRoot(unpacked));
    }

    [Fact]
    public void SelfUpdateService_ValidateInstall_RejectsPayloadWithoutRunningExecutable()
    {
        string payload = Path.Combine(_tempDir, "payload");
        string install = Path.Combine(_tempDir, "install");
        Directory.CreateDirectory(payload);
        Directory.CreateDirectory(install);
        File.WriteAllText(Path.Combine(payload, "LL.App.exe"), "x");

        Assert.True(SelfUpdateService.ValidateInstall(payload, install, "LL.App.exe").IsSuccess);
        Result mismatch = SelfUpdateService.ValidateInstall(payload, install, "dotnet.exe");
        Assert.Equal("self_update.payload_mismatch", mismatch.Error!.Code);
    }

    [Fact]
    public void SelfUpdateService_ValidateInstall_RefusesADevBuildThatWouldMixInASelfContainedPackage()
    {
        string payload = Path.Combine(_tempDir, "payload");
        string dev = Path.Combine(_tempDir, "bin-release");
        string published = Path.Combine(_tempDir, "LL-0.4.0-win-x64");
        foreach (string dir in (string[])[payload, dev, published])
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(Path.Combine(payload, "LL.App.exe"), "x");
        // dotnet build output: needs the shared .NET install.
        File.WriteAllText(Path.Combine(dev, "LL.App.runtimeconfig.json"),
            """{ "runtimeOptions": { "tfm": "net10.0", "framework": { "name": "Microsoft.NETCore.App", "version": "10.0.0" } } }""");
        // Release zip: carries its own .NET.
        File.WriteAllText(Path.Combine(published, "LL.App.runtimeconfig.json"),
            """{ "runtimeOptions": { "tfm": "net10.0", "includedFrameworks": [ { "name": "Microsoft.NETCore.App", "version": "10.0.15" } ] } }""");

        Result devResult = SelfUpdateService.ValidateInstall(payload, dev, "LL.App.exe");

        Assert.Equal("self_update.dev_build", devResult.Error?.Code);
        Assert.True(SelfUpdateService.ValidateInstall(payload, published, "LL.App.exe").IsSuccess);
        Assert.True(SelfUpdateService.EnsurePublishedBuild(Path.Combine(_tempDir, "single-file"), "LL.App.exe").IsSuccess);
    }

    [Fact]
    public void SelfUpdateService_InstallerScripts_WaitCopyAndRelaunchWithQuotedPaths()
    {
        string win = SelfUpdateService.BuildWindowsInstallerScript(4242, @"C:\st'age\LL", @"C:\Apps\LL", "LL.App.exe", @"C:\logs\self-update.log");
        Assert.Contains("Wait-Process -Id 4242", win, StringComparison.Ordinal);
        Assert.Contains(@"$src = 'C:\st''age\LL'", win, StringComparison.Ordinal);
        Assert.Contains("robocopy.exe $src $dst /E", win, StringComparison.Ordinal);
        Assert.Contains("Start-Process -FilePath $exe", win, StringComparison.Ordinal);

        string unix = SelfUpdateService.BuildUnixInstallerScript(4242, "/tmp/st'age/LL", "/opt/LL", "LL.App", "/tmp/self-update.log");
        Assert.StartsWith("#!/bin/sh", unix, StringComparison.Ordinal);
        Assert.Contains("kill -0 4242", unix, StringComparison.Ordinal);
        Assert.Contains("SRC='/tmp/st'\\''age/LL'", unix, StringComparison.Ordinal);
        Assert.Contains("nohup \"$EXE\"", unix, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InstallReleaseAsync_ZipSlipEntry_FailsWithoutWritingOutside()
    {
        Directory.CreateDirectory(_tempDir);
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        string maliciousZip = Path.Combine(_tempDir, "slip.zip");
        await using (FileStream fs = File.Create(maliciousZip))
        using (ZipArchive archive = new(fs, ZipArchiveMode.Create))
        {
            ZipArchiveEntry entry = archive.CreateEntry("../../evil.txt");
            await using Stream stream = entry.Open();
            await stream.WriteAsync(Encoding.UTF8.GetBytes("nope"));
        }

        IGitHubReleaseClient client = Substitute.For<IGitHubReleaseClient>();
        client.DownloadFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<double>?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                string dest = call.ArgAt<string>(1);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(maliciousZip, dest, overwrite: true);
                return Task.FromResult(Result.Success());
            });

        LarpRuntimeManager runtimeManager = new(paths);
        LarpUpdateService updater = new(client, runtimeManager, paths);
        LarpReleaseInfo release = new("amd-slip", "Slip", DateTimeOffset.UtcNow, "", [new ReleaseAssetInfo("slip.zip", 10, "https://example.invalid/slip.zip")]);

        Result<string> result = await updater.InstallReleaseAsync(release);

        Assert.True(result.IsFailure);
        Assert.Equal("update.install_failed", result.Error?.Code);
        Assert.False(File.Exists(Path.Combine(paths.WorkspaceDirectory, "evil.txt")));
    }

    [Fact]
    public async Task RegisterExternalInstallationAsync_PreConfiguredFolder_DetectsMetadataAndActivates()
    {
        Directory.CreateDirectory(_tempDir);
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        string extRoot = Path.Combine(_tempDir, "larp-amd-fix-4.2");
        Directory.CreateDirectory(Path.Combine(extRoot, "bin", "shader-replace"));
        Directory.CreateDirectory(Path.Combine(extRoot, "data"));
        await File.WriteAllTextAsync(Path.Combine(extRoot, "bin", "larp.exe"), "stub");
        await File.WriteAllTextAsync(Path.Combine(extRoot, "BUILD.txt"), "larp.exe tag amd-4.6");
        await File.WriteAllTextAsync(Path.Combine(extRoot, "game-dir.txt"), @"D:\LocalGames\Title");
        await File.WriteAllTextAsync(Path.Combine(extRoot, "launcher.ini"), "s");
        await File.WriteAllTextAsync(Path.Combine(extRoot, "options.ini"), "wave_lanes = 32\n");

        LarpRuntimeManager manager = new(paths);
        Result<LocalLarpInstallation> register = await manager.RegisterExternalInstallationAsync(extRoot);

        Assert.True(register.IsSuccess);
        Assert.False(register.Value.IsManaged);
        Assert.Equal("larp-amd-fix-4.2", register.Value.DisplayName);
        Assert.Equal("larp.exe tag amd-4.6", register.Value.DetectedBuildInfo);
        Assert.Equal(@"D:\LocalGames\Title", register.Value.DetectedGameDirectory);
        Assert.Equal(LL.Core.Configuration.ConsoleProfile.SeriesS, register.Value.DetectedConsoleProfile);
        Assert.Equal(Path.Combine(extRoot, "options.ini"), register.Value.OptionsIniPath);

        Result<LocalLarpInstallation?> active = await manager.GetActiveInstallationAsync();
        Assert.True(active.IsSuccess);
        Assert.Equal(register.Value.Id, active.Value?.Id);

        Result removed = await manager.RemoveExternalInstallationAsync(register.Value.Id);
        Assert.True(removed.IsSuccess);
    }

    [Fact]
    public async Task PruneMissingInstallationsAsync_DeletedExternalFolder_UnregistersAndClearsActivePointer()
    {
        Directory.CreateDirectory(_tempDir);
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        string keptRoot = Path.Combine(_tempDir, "larp-kept");
        string goneRoot = Path.Combine(_tempDir, "larp-amd-fix-4.2");
        foreach (string root in new[] { keptRoot, goneRoot })
        {
            await CreateExternalPackageAsync(root);
        }

        LarpRuntimeManager manager = new(paths);
        Result<LocalLarpInstallation> kept = await manager.RegisterExternalInstallationAsync(keptRoot);
        Result<LocalLarpInstallation> gone = await manager.RegisterExternalInstallationAsync(goneRoot); // becomes active
        Assert.True(kept.IsSuccess && gone.IsSuccess);

        Directory.Delete(goneRoot, recursive: true);

        Result<IReadOnlyList<MissingLarpInstallation>> pruned = await manager.PruneMissingInstallationsAsync();

        Assert.True(pruned.IsSuccess);
        MissingLarpInstallation missing = Assert.Single(pruned.Value);
        Assert.Equal(gone.Value.Id, missing.Id);
        Assert.Equal("larp-amd-fix-4.2", missing.DisplayName);
        Assert.False(missing.IsManaged);
        Assert.False(File.Exists(paths.ActiveRuntimeFilePath));

        Result<IReadOnlyList<LocalLarpInstallation>> all = await manager.GetInstallationsAsync();
        Assert.Equal(kept.Value.Id, Assert.Single(all.Value).Id);

        // Second run is a no-op: nothing left to report.
        Assert.Empty((await manager.PruneMissingInstallationsAsync()).Value);
    }

    [Fact]
    public async Task PruneMissingInstallationsAsync_ActiveManagedRuntimeDeleted_ReportsManagedAndKeepsData()
    {
        Directory.CreateDirectory(_tempDir);
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        string runtimeDir = paths.GetRuntimeDirectory("amd-4.6.1");
        Directory.CreateDirectory(Path.Combine(runtimeDir, "bin"));
        await File.WriteAllTextAsync(Path.Combine(runtimeDir, "bin", "larp.exe"), "stub");
        Directory.CreateDirectory(paths.DataDirectory);
        string savePath = Path.Combine(paths.DataDirectory, "options.ini");
        await File.WriteAllTextAsync(savePath, "wave_lanes = 32\n");

        LarpRuntimeManager manager = new(paths);
        Assert.True((await manager.ActivateTagAsync("amd-4.6.1")).IsSuccess);
        Directory.Delete(runtimeDir, recursive: true);

        Result<IReadOnlyList<MissingLarpInstallation>> pruned = await manager.PruneMissingInstallationsAsync();

        MissingLarpInstallation missing = Assert.Single(pruned.Value);
        Assert.Equal("amd-4.6.1", missing.Id);
        Assert.True(missing.IsManaged);
        Assert.False(File.Exists(paths.ActiveRuntimeFilePath));
        Assert.True(File.Exists(savePath));
    }

    [Fact]
    public async Task RegisterExternalInstallationAsync_BinFolderSelected_UsesPackageRoot()
    {
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        string root = Path.Combine(_tempDir, "larp-amd-fix-4.2");
        await CreateExternalPackageAsync(root);

        Result<LocalLarpInstallation> register = await new LarpRuntimeManager(paths, useRecycleBin: false)
            .RegisterExternalInstallationAsync(Path.Combine(root, "bin") + Path.DirectorySeparatorChar);

        Assert.True(register.IsSuccess);
        Assert.Equal(root, register.Value.RootPath);
        Assert.Equal(Path.Combine(root, "bin", "larp.exe"), register.Value.ExecutablePath);
    }

    [Fact]
    public async Task RegisterExternalInstallationAsync_FolderWithoutLarpExe_FailsWithMissingExe()
    {
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        string root = Path.Combine(_tempDir, "random-folder");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "larp.exe"), "stray exe outside bin");

        Result<LocalLarpInstallation> register = await new LarpRuntimeManager(paths, useRecycleBin: false)
            .RegisterExternalInstallationAsync(root);

        Assert.True(register.IsFailure);
        Assert.Equal("runtime.package_missing_exe", register.Error?.Code);
    }

    [Fact]
    public async Task RegisterExternalInstallationAsync_IncompletePackage_FailsWithIncomplete()
    {
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        string root = Path.Combine(_tempDir, "half-extracted");
        Directory.CreateDirectory(Path.Combine(root, "bin"));
        await File.WriteAllTextAsync(Path.Combine(root, "bin", "larp.exe"), "stub");

        Result<LocalLarpInstallation> register = await new LarpRuntimeManager(paths, useRecycleBin: false)
            .RegisterExternalInstallationAsync(root);

        Assert.True(register.IsFailure);
        Assert.Equal("runtime.package_incomplete", register.Error?.Code);
    }

    [Fact]
    public async Task PruneMissingInstallationsAsync_FolderNoLongerAPackage_ReportsInvalidPackage()
    {
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        string root = Path.Combine(_tempDir, "larp-broken");
        await CreateExternalPackageAsync(root);
        LarpRuntimeManager manager = new(paths, useRecycleBin: false);
        Assert.True((await manager.RegisterExternalInstallationAsync(root)).IsSuccess);

        File.Delete(Path.Combine(root, "bin", "larp.exe"));

        MissingLarpInstallation missing = Assert.Single((await manager.PruneMissingInstallationsAsync()).Value);
        Assert.Equal(MissingInstallationReason.InvalidPackage, missing.Reason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteInstallationAsync_ManagedRuntime_RemovesFolderAndDataOnlyWhenAsked(bool deleteData)
    {
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        string runtimeDir = paths.GetRuntimeDirectory("amd-4.6.1");
        Directory.CreateDirectory(Path.Combine(runtimeDir, "bin"));
        await File.WriteAllTextAsync(Path.Combine(runtimeDir, "bin", "larp.exe"), "stub");
        Directory.CreateDirectory(paths.DataDirectory);
        string save = Path.Combine(paths.DataDirectory, "options.ini");
        await File.WriteAllTextAsync(save, "wave_lanes = 32\n");
        LarpRuntimeManager manager = new(paths, useRecycleBin: false);
        Assert.True((await manager.ActivateTagAsync("amd-4.6.1")).IsSuccess);

        Result deleted = await manager.DeleteInstallationAsync("amd-4.6.1", deleteData);

        Assert.True(deleted.IsSuccess);
        Assert.False(Directory.Exists(runtimeDir));
        Assert.Equal(!deleteData, File.Exists(save));
        Assert.False(File.Exists(paths.ActiveRuntimeFilePath));
        Assert.Empty((await manager.GetInstallationsAsync()).Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteInstallationAsync_ExternalFolder_UnregistersAndKeepsProgramFiles(bool deleteData)
    {
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        string root = Path.Combine(_tempDir, "larp-amd-fix-4.2");
        await CreateExternalPackageAsync(root);
        Directory.CreateDirectory(Path.Combine(root, "data"));
        string save = Path.Combine(root, "data", "save.bin");
        await File.WriteAllTextAsync(save, "progress");
        LarpRuntimeManager manager = new(paths, useRecycleBin: false);
        Result<LocalLarpInstallation> register = await manager.RegisterExternalInstallationAsync(root);

        Result deleted = await manager.DeleteInstallationAsync(register.Value.Id, deleteData);

        Assert.True(deleted.IsSuccess);
        Assert.True(File.Exists(Path.Combine(root, "bin", "larp.exe")));
        Assert.Equal(!deleteData, File.Exists(save));
        Assert.Empty((await manager.GetInstallationsAsync()).Value);
        Assert.False(File.Exists(paths.ActiveRuntimeFilePath));
    }

    [Fact]
    public async Task DeleteInstallationAsync_PathTraversalId_IsRejected()
    {
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        Directory.CreateDirectory(paths.WorkspaceDirectory);

        Result deleted = await new LarpRuntimeManager(paths, useRecycleBin: false)
            .DeleteInstallationAsync(Path.Combine("..", ".."), deleteData: false);

        Assert.True(deleted.IsFailure);
        Assert.True(Directory.Exists(paths.WorkspaceDirectory));
    }

    private static async Task CreateExternalPackageAsync(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "bin", "shader-replace"));
        await File.WriteAllTextAsync(Path.Combine(root, "bin", "larp.exe"), "stub");
        await File.WriteAllTextAsync(Path.Combine(root, "BUILD.txt"), "larp.exe tag amd-4.6");
    }

    private async Task<string> CreateSampleRuntimeZipAsync(string fileName, string version)
    {
        Directory.CreateDirectory(_tempDir);
        string path = Path.Combine(_tempDir, fileName);
        await using FileStream fs = File.Create(path);
        using ZipArchive archive = new(fs, ZipArchiveMode.Create);
        ZipArchiveEntry entry = archive.CreateEntry($"larp-{version}/bin/larp.exe");
        await using Stream stream = entry.Open();
        await stream.WriteAsync(Encoding.UTF8.GetBytes($"stub-exe-{version}"));
        return path;
    }

    private static async Task<string> ComputeSha256Async(string filePath)
    {
        await using FileStream fs = File.OpenRead(filePath);
        return await Sha256Verifier.ComputeHexAsync(fs);
    }
}
