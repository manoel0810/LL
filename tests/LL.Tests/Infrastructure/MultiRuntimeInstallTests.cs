using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Runtimes;
using LL.Core.Updates;
using LL.Infrastructure.Execution;
using LL.Infrastructure.Runtimes;
using LL.Infrastructure.System;
using LL.Infrastructure.Updates;
using LL.Tests.Runtimes;
using NSubstitute;
using Xunit;

namespace LL.Tests.Infrastructure;

/// <summary>
/// M2: FULL / UPDATE installs per runtime and channel with synthetic packages shaped like the real releases
/// (LarpCity zips wrap everything in <c>Larp/</c>; larp-amd zips do not) and a mocked GitHub client.
/// </summary>
public sealed class MultiRuntimeInstallTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ll-m2-{Guid.NewGuid():N}");
    private readonly WorkspacePaths _paths;
    private readonly IGitHubReleaseClient _client = Substitute.For<IGitHubReleaseClient>();
    private readonly Dictionary<string, string> _downloads = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _texts = new(StringComparer.Ordinal);
    private readonly RuntimeManifest _city = RuntimeTestData.LoadBundled(RuntimeIds.LarpCity);
    private readonly RuntimeManifest _amd = RuntimeTestData.LoadBundled(RuntimeIds.LarpAmd);
    private readonly LarpRuntimeManager _manager;
    private readonly LarpUpdateService _updater;

    public MultiRuntimeInstallTests()
    {
        _paths = new WorkspacePaths(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        Directory.CreateDirectory(_paths.BundledRuntimeCatalogDirectory);
        foreach (string file in Directory.GetFiles(RuntimeTestData.CatalogDirectory, "*.json"))
        {
            File.Copy(file, Path.Combine(_paths.BundledRuntimeCatalogDirectory, Path.GetFileName(file)));
        }

        _client.DownloadFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<double>?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(call.ArgAt<string>(1))!);
                File.Copy(_downloads[call.ArgAt<string>(0)], call.ArgAt<string>(1), overwrite: true);
                return Task.FromResult(Result.Success());
            });
        _client.DownloadTextAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(_texts.TryGetValue(call.ArgAt<string>(0), out string? text)
                ? Result<string>.Success(text)
                : Result<string>.Failure("github.http_error", "404")));

        _manager = new LarpRuntimeManager(_paths, useRecycleBin: false, new JsonRuntimeCatalogService(_paths));
        _updater = new LarpUpdateService(_client, _manager, _paths);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Full_LarpCityChannel_InstallsIntoItsOwnFolderVerifiedAndActive()
    {
        (string url, string sha) = Package("amd-full", CityPackage("amd-1.3.0"));
        LarpReleaseInfo release = CityStable(("larp-v1.3.0-amd-windows-amd-FULL.zip", url, sha), notesDigest: sha.ToUpperInvariant());

        Result<RuntimeInstallOutcome> result = await _updater.InstallReleaseAsync(Request(release, "windows-amd"));

        Assert.True(result.IsSuccess, result.Error?.Message);
        LocalLarpInstallation installed = result.Value.Installation;
        Assert.Equal("larpcity/windows-amd/v1.3.0", installed.Id);
        Assert.Equal(Path.Combine(_paths.RuntimesRootDirectory, "larpcity", "windows-amd", "v1.3.0"), installed.RootPath);
        Assert.Equal((RuntimeIds.LarpCity, "windows-amd", RuntimeInstallMode.Full), (installed.RuntimeId, installed.ChannelId, installed.InstallMode));
        Assert.True(installed.IsManaged);
        Assert.Equal("amd-1.3.0", await File.ReadAllTextAsync(installed.ExecutablePath));
        Assert.Equal("larp-v1.3.0-amd-windows-amd-FULL.zip", result.Value.PackageAssetName);
        Assert.Equal(sha, result.Value.VerifiedSha256);
        Assert.Equal(installed.Id, (await _manager.GetActiveTagAsync()).Value);
        Assert.True(File.Exists(Path.Combine(installed.RootPath, RuntimeInstallMarker.FileName)));
        Assert.Empty((await _manager.GetInstalledTagsAsync()).Value); // the legacy tag list stays legacy-only
        Assert.False(Directory.Exists(_paths.StagingDirectory) && Directory.EnumerateFileSystemEntries(_paths.StagingDirectory).Any());
    }

    [Fact]
    public async Task Full_LarpAmdSingleChannel_UsesRuntimeFolderWithoutChannelAndIgnoresLooseExe()
    {
        (string url, string sha) = Package("amd", new Dictionary<string, string>
        {
            ["bin/larp.exe"] = "amd-4.6.1",
            ["bin/shader-replace/readme.txt"] = "x",
            ["BUILD.txt"] = "larp.exe tag amd-4.6.1"
        });
        LarpReleaseInfo release = new("amd-4.6.1", "amd-4.6.1", DateTimeOffset.UtcNow, "**Shader recompile: no**",
        [
            new ReleaseAssetInfo("larp-amd-4.6.1.zip", 1, url, sha),
            new ReleaseAssetInfo("larp.exe", 1, "https://example.invalid/loose-larp.exe", new string('9', 64))
        ]);

        Result<RuntimeInstallOutcome> result = await _updater.InstallReleaseAsync(new RuntimeInstallRequest(_amd, _amd.Channels[0], release));

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal("larp-amd/amd-4.6.1", result.Value.Installation.Id);
        Assert.Equal(Path.Combine(_paths.RuntimesRootDirectory, "larp-amd", "amd-4.6.1"), result.Value.Installation.RootPath);
    }

    [Fact]
    public async Task Checksum_IsRequiredAndAllPublishedSourcesMustAgree()
    {
        (string url, string sha) = Package("amd-full", CityPackage("x"));
        string other = new('f', 64);

        Result<RuntimeInstallOutcome> missing = await _updater.InstallReleaseAsync(Request(CityStable(("larp-v1.3.0-amd-windows-amd-FULL.zip", url, null)), "windows-amd"));
        Result<RuntimeInstallOutcome> conflict = await _updater.InstallReleaseAsync(Request(CityStable(("larp-v1.3.0-amd-windows-amd-FULL.zip", url, sha), notesDigest: other), "windows-amd"));

        Assert.Equal("runtime.checksum_missing", missing.Error?.Code);
        Assert.Equal("runtime.checksum_conflict", conflict.Error?.Code);
        Assert.Contains("release notes", conflict.Error!.Message, StringComparison.Ordinal);
        await _client.DidNotReceiveWithAnyArgs().DownloadFileAsync(default!, default!, default, default);
        Assert.False(Directory.Exists(Path.Combine(_paths.RuntimesRootDirectory, "larpcity")));
    }

    [Fact]
    public async Task Checksum_MismatchAfterDownloadInstallsNothing()
    {
        (string url, _) = Package("amd-full", CityPackage("x"));

        Result<RuntimeInstallOutcome> result = await _updater.InstallReleaseAsync(
            Request(CityStable(("larp-v1.3.0-amd-windows-amd-FULL.zip", url, new string('0', 64))), "windows-amd"));

        Assert.Equal("update.checksum_mismatch", result.Error?.Code);
        Assert.False(Directory.Exists(Path.Combine(_paths.RuntimesRootDirectory, "larpcity")));
        Assert.Null((await _manager.GetActiveTagAsync()).Value);
    }

    [Fact]
    public async Task Checksum_FromChannelSumsFileWhenTheAssetHasNoDigest()
    {
        (string url, string sha) = Package("rc", CityPackage("rc.1"));
        _texts["https://example.invalid/SHA256SUMS.txt"] = $"{sha}  larp-v1.3.1-rc.1-windows-FULL.zip\n{new string('1', 64)}  other.zip\n";
        LarpReleaseInfo rc = Release("v1.3.1-rc.1", prerelease: true, ("larp-v1.3.1-rc.1-windows-FULL.zip", url, null), ("SHA256SUMS.txt", "https://example.invalid/SHA256SUMS.txt", null));

        Result<RuntimeInstallOutcome> result = await _updater.InstallReleaseAsync(Request(rc, "windows-nvidia"));

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal("larpcity/windows-nvidia/v1.3.1-rc.1", result.Value.Installation.Id);
    }

    [Fact]
    public async Task Install_RefusesForeignChannelMissingAssetFailedDownloadAndPackageWithoutProgram()
    {
        RuntimeChannelSpec foreign = _amd.Channels[0] with { Id = "windows-everything" };
        Assert.Equal("runtime.unknown_channel", (await _updater.InstallReleaseAsync(
            new RuntimeInstallRequest(_city, foreign, RuntimeTestData.LarpCityStable130))).Error?.Code);

        // v1.3.0 has no Intel Arc package.
        Assert.Equal("runtime.asset_not_found", (await _updater.InstallReleaseAsync(
            Request(RuntimeTestData.LarpCityStable130, "windows-arc"))).Error?.Code);

        _client.DownloadFileAsync("https://example.invalid/offline.zip", Arg.Any<string>(), Arg.Any<IProgress<double>?>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure("github.http_error", "503"));
        Assert.Equal("github.http_error", (await _updater.InstallReleaseAsync(
            Request(CityStable(("larp-v1.3.0-amd-windows-amd-FULL.zip", "https://example.invalid/offline.zip", new string('a', 64))), "windows-amd"))).Error?.Code);

        (string url, string sha) = Package("no-exe", new Dictionary<string, string> { ["Larp/README.md"] = "docs only" });
        Assert.Equal("runtime.package_invalid", (await _updater.InstallReleaseAsync(
            Request(CityStable(("larp-v1.3.0-amd-windows-amd-FULL.zip", url, sha)), "windows-amd"))).Error?.Code);

        Assert.False(Directory.Exists(Path.Combine(_paths.RuntimesRootDirectory, "larpcity")));
    }

    [Fact]
    public async Task ZipSlipEntry_IsBlockedAndLeavesNothingBehind()
    {
        Dictionary<string, string> evil = CityPackage("x");
        evil["../../escaped.txt"] = "pwned";
        (string url, string sha) = Package("evil", evil);

        Result<RuntimeInstallOutcome> result = await _updater.InstallReleaseAsync(
            Request(CityStable(("larp-v1.3.0-amd-windows-amd-FULL.zip", url, sha)), "windows-amd"));

        Assert.Equal("runtime.install_failed", result.Error?.Code);
        Assert.Contains("Zip-Slip", result.Error!.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_tempDir, "escaped.txt", SearchOption.AllDirectories));
        Assert.False(Directory.Exists(Path.Combine(_paths.RuntimesRootDirectory, "larpcity")));
    }

    [Fact]
    public async Task Update_OverManagedBase_BuildsNewVersionKeepsUserFilesAndLeavesBaseForRollback()
    {
        LocalLarpInstallation baseInstall = await InstallCityNvidiaBaseAsync();
        await File.WriteAllTextAsync(Path.Combine(baseInstall.RootPath, "user.env"), "LARP_HDR=1");
        await File.WriteAllTextAsync(Path.Combine(baseInstall.RootPath, "user.ps1"), "$env:LARP_X = 1");
        Directory.CreateDirectory(Path.Combine(baseInstall.RootPath, "data"));
        await File.WriteAllTextAsync(Path.Combine(baseInstall.RootPath, "data", "save.dat"), "MY SAVE");
        Directory.CreateDirectory(Path.Combine(baseInstall.RootPath, "cache", "shaders"));
        await File.WriteAllTextAsync(Path.Combine(baseInstall.RootPath, "cache", "shaders", "a.bin"), "cache");
        Directory.CreateDirectory(Path.Combine(baseInstall.RootPath, "mods"));
        await File.WriteAllTextAsync(Path.Combine(baseInstall.RootPath, "mods", "m.asi"), "mod");

        (string url, string sha) = Package("update", new Dictionary<string, string>
        {
            ["Larp/bin/larp.exe"] = "nvidia-1.3.1-rc.1",
            ["Larp/bin/launch.ps1"] = "new launcher",
            ["Larp/user.env"] = "SHIPPED DEFAULTS",
            ["Larp/data/save.dat"] = "EMPTY TEMPLATE"
        });
        LarpReleaseInfo rc = Release("v1.3.1-rc.1", prerelease: true, ("larp-v1.3.1-rc.1-windows-UPDATE.zip", url, sha), ("larp-v1.3.1-rc.1-windows-FULL.zip", "https://example.invalid/unused", null));

        Result<RuntimeInstallOutcome> result = await _updater.InstallReleaseAsync(
            Request(rc, "windows-nvidia", RuntimeInstallMode.IncrementalUpdate, baseInstall.Id));

        Assert.True(result.IsSuccess, result.Error?.Message);
        LocalLarpInstallation updated = result.Value.Installation;
        Assert.Equal("larpcity/windows-nvidia/v1.3.1-rc.1", updated.Id);
        Assert.Equal(RuntimeInstallMode.IncrementalUpdate, updated.InstallMode);
        Assert.Equal("nvidia-1.3.1-rc.1", await File.ReadAllTextAsync(updated.ExecutablePath));
        Assert.Equal("new launcher", await ReadAsync(updated, "bin", "launch.ps1"));
        Assert.Equal("LARP_HDR=1", await ReadAsync(updated, "user.env"));
        Assert.Equal("$env:LARP_X = 1", await ReadAsync(updated, "user.ps1"));
        Assert.Equal("MY SAVE", await ReadAsync(updated, "data", "save.dat"));
        Assert.Equal("cache", await ReadAsync(updated, "cache", "shaders", "a.bin"));
        Assert.Equal("mod", await ReadAsync(updated, "mods", "m.asi"));
        Assert.True(File.Exists(Path.Combine(updated.RootPath, "bin", "shader-replace", "readme.txt"))); // carried from the base

        // The base stays as it was, so going back is one activation.
        Assert.Equal("nvidia-1.3.0", await File.ReadAllTextAsync(baseInstall.ExecutablePath));
        Assert.Equal(updated.Id, (await _manager.GetActiveTagAsync()).Value);
        Assert.True((await _manager.ActivateTagAsync(baseInstall.Id)).IsSuccess);

        string marker = await File.ReadAllTextAsync(Path.Combine(updated.RootPath, RuntimeInstallMarker.FileName));
        Assert.Contains("\"incrementalUpdate\"", marker, StringComparison.Ordinal);
        Assert.Contains(baseInstall.Id, marker, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Update_RefusesMissingBaseOtherChannelAndUnconfirmedLocalFolder()
    {
        LocalLarpInstallation baseInstall = await InstallCityNvidiaBaseAsync();
        (string url, string sha) = Package("update-amd", new Dictionary<string, string> { ["Larp/bin/larp.exe"] = "x" });
        LarpReleaseInfo amdRc = Release("v1.3.1-amd-rc.1", prerelease: true, ("larp-v1.3.1-amd-rc.1-windows-amd-UPDATE.zip", url, sha), ("larp-v1.3.1-amd-rc.1-windows-amd-FULL.zip", url, sha));

        Assert.Equal("runtime.update_base_required", (await _updater.InstallReleaseAsync(
            Request(amdRc, "windows-amd", RuntimeInstallMode.IncrementalUpdate))).Error?.Code);
        Assert.Equal("runtime.update_base_not_found", (await _updater.InstallReleaseAsync(
            Request(amdRc, "windows-amd", RuntimeInstallMode.IncrementalUpdate, "larpcity/windows-amd/v0"))).Error?.Code);
        Assert.Equal("runtime.update_base_mismatch", (await _updater.InstallReleaseAsync(
            Request(amdRc, "windows-amd", RuntimeInstallMode.IncrementalUpdate, baseInstall.Id))).Error?.Code);

        LocalLarpInstallation local = await RegisterLocalCityFolderAsync("larp-v1.3.0-amd-windows-amd-FULL");
        Assert.Equal("windows-amd", local.ChannelId);
        Assert.Equal("runtime.update_in_place_not_confirmed", (await _updater.InstallReleaseAsync(
            Request(amdRc, "windows-amd", RuntimeInstallMode.IncrementalUpdate, local.Id))).Error?.Code);
        Assert.Equal("old", await File.ReadAllTextAsync(local.ExecutablePath));
    }

    [Fact]
    public async Task Update_InPlaceOnConfirmedLocalFolder_ReplacesProgramAndKeepsUserFiles()
    {
        LocalLarpInstallation local = await RegisterLocalCityFolderAsync("larp-v1.3.0-windows-FULL");
        await File.WriteAllTextAsync(Path.Combine(local.RootPath, "user.env"), "MINE");
        (string url, string sha) = Package("update", new Dictionary<string, string>
        {
            ["Larp/bin/larp.exe"] = "new",
            ["Larp/user.env"] = "SHIPPED",
            ["Larp/bin/new-helper.dll"] = "added"
        });
        LarpReleaseInfo rc = Release("v1.3.1-rc.1", prerelease: true, ("larp-v1.3.1-rc.1-windows-UPDATE.zip", url, sha), ("larp-v1.3.1-rc.1-windows-FULL.zip", url, sha));

        Result<RuntimeInstallOutcome> result = await _updater.InstallReleaseAsync(
            Request(rc, "windows-nvidia", RuntimeInstallMode.IncrementalUpdate, local.Id, allowInPlace: true));

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal(local.Id, result.Value.Installation.Id);
        Assert.Equal("new", await File.ReadAllTextAsync(local.ExecutablePath));
        Assert.Equal("MINE", await File.ReadAllTextAsync(Path.Combine(local.RootPath, "user.env")));
        Assert.True(File.Exists(Path.Combine(local.RootPath, "bin", "new-helper.dll")));
        Assert.False(File.Exists(Path.Combine(local.RootPath, RuntimeInstallMarker.FileName))); // LL does not tag folders it does not own
    }

    [Fact]
    public async Task Update_InPlaceFailure_RollsTheFolderBack()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // relies on Windows refusing to overwrite a file that is open without sharing
        }

        LocalLarpInstallation local = await RegisterLocalCityFolderAsync("larp-v1.3.0-windows-FULL");
        string launcher = Path.Combine(local.RootPath, "bin", "launch.ps1");
        await File.WriteAllTextAsync(launcher, "old launcher");
        (string url, string sha) = Package("update", new Dictionary<string, string>
        {
            ["Larp/bin/a-new.dll"] = "added",
            ["Larp/bin/larp.exe"] = "new",
            ["Larp/bin/launch.ps1"] = "new launcher"
        });
        LarpReleaseInfo rc = Release("v1.3.1-rc.1", prerelease: true, ("larp-v1.3.1-rc.1-windows-UPDATE.zip", url, sha), ("larp-v1.3.1-rc.1-windows-FULL.zip", url, sha));

        Result<RuntimeInstallOutcome> result;
        using (new FileStream(launcher, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = await _updater.InstallReleaseAsync(
                Request(rc, "windows-nvidia", RuntimeInstallMode.IncrementalUpdate, local.Id, allowInPlace: true));
        }

        Assert.Equal("runtime.update_in_place_failed", result.Error?.Code);
        Assert.Equal("old", await File.ReadAllTextAsync(local.ExecutablePath));
        Assert.Equal("old launcher", await File.ReadAllTextAsync(launcher));
        Assert.False(File.Exists(Path.Combine(local.RootPath, "bin", "a-new.dll")));
    }

    [Fact]
    public async Task Full_ReinstallOfSameTag_KeepsUserFilesOfTheReplacedFolder()
    {
        LocalLarpInstallation first = await InstallCityNvidiaBaseAsync();
        await File.WriteAllTextAsync(Path.Combine(first.RootPath, "user.env"), "MINE");
        Directory.CreateDirectory(Path.Combine(first.RootPath, "data"));
        await File.WriteAllTextAsync(Path.Combine(first.RootPath, "data", "save.dat"), "MY SAVE");

        LocalLarpInstallation again = await InstallCityNvidiaBaseAsync("nvidia-1.3.0-repaired");

        Assert.Equal(first.Id, again.Id);
        Assert.Equal("nvidia-1.3.0-repaired", await File.ReadAllTextAsync(again.ExecutablePath));
        Assert.Equal("MINE", await ReadAsync(again, "user.env"));
        Assert.Equal("MY SAVE", await ReadAsync(again, "data", "save.dat"));
    }

    [Fact]
    public async Task FetchReleases_UsesTheRuntimesForgeAndRepositoryAndStampsItsId()
    {
        // LarpCity moved from GitHub to its own Forgejo server (2026-12-10).
        Assert.Equal(RuntimeSourceKind.Forgejo, _city.Source.Kind);
        _client.FetchForgejoReleasesAsync(new Uri("https://git.larpcity.xyz/"), "larpcity", "larp", Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Success([RuntimeTestData.LarpCityStable130 with { RuntimeId = RuntimeIds.LarpAmd }]));

        Result<IReadOnlyList<LarpReleaseInfo>> releases = await _updater.FetchReleasesAsync(_city);

        Assert.Equal(RuntimeIds.LarpCity, Assert.Single(releases.Value).RuntimeId);
        await _client.DidNotReceive().FetchReleasesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Manager_ListsLegacyAndNewLayoutsAndRejectsUnsafeIds()
    {
        string legacyBin = Path.Combine(_paths.GetRuntimeDirectory("amd-4.6"), "bin");
        Directory.CreateDirectory(legacyBin);
        await File.WriteAllTextAsync(Path.Combine(legacyBin, "larp.exe"), "legacy");
        LocalLarpInstallation city = await InstallCityNvidiaBaseAsync();

        IReadOnlyList<LocalLarpInstallation> all = (await _manager.GetInstallationsAsync()).Value;

        LocalLarpInstallation legacy = Assert.Single(all, static i => i.Id == "amd-4.6");
        Assert.Equal(RuntimeIds.LarpAmd, legacy.RuntimeId);
        Assert.Contains(all, i => i.Id == city.Id && i.RuntimeId == RuntimeIds.LarpCity);
        Assert.Equal(["amd-4.6"], (await _manager.GetInstalledTagsAsync()).Value);

        foreach (string unsafeId in new[] { "larpcity/../../ws", "larp/amd-4.6", "..\\..\\x", "larpcity/windows-nvidia/missing" })
        {
            Assert.Equal("runtime.not_installed", (await _manager.ActivateTagAsync(unsafeId)).Error?.Code);
            Assert.Equal("runtime.not_installed", (await _manager.DeleteInstallationAsync(unsafeId, deleteData: false)).Error?.Code);
        }

        Assert.True((await _manager.DeleteInstallationAsync(city.Id, deleteData: false)).IsSuccess);
        Assert.False(Directory.Exists(Path.Combine(_paths.RuntimesRootDirectory, "larpcity"))); // empty channel/runtime folders go too
        Assert.True(Directory.Exists(_paths.GetRuntimeDirectory("amd-4.6")));
        Assert.Null((await _manager.GetActiveTagAsync()).Value);
    }

    [Fact]
    public async Task Manager_RegistersLocalFoldersWithTheirDetectedRuntime()
    {
        LocalLarpInstallation city = await RegisterLocalCityFolderAsync("Larp");
        Assert.Equal(RuntimeIds.LarpCity, city.RuntimeId);
        Assert.Null(city.ChannelId); // "Larp" does not tell which channel

        string amdRoot = Path.Combine(_tempDir, "external", "larp-amd-fix-4.2");
        Directory.CreateDirectory(Path.Combine(amdRoot, "bin", "shader-replace"));
        await File.WriteAllTextAsync(Path.Combine(amdRoot, "bin", "larp.exe"), "amd");
        await File.WriteAllTextAsync(Path.Combine(amdRoot, "BUILD.txt"), "larp.exe tag amd-4.6");
        LocalLarpInstallation amd = (await _manager.RegisterExternalInstallationAsync(amdRoot)).Value;
        Assert.Equal((RuntimeIds.LarpAmd, "windows-amd"), (amd.RuntimeId, amd.ChannelId));

        string json = await File.ReadAllTextAsync(_paths.ExternalRuntimesFilePath);
        Assert.Contains("\"RuntimeId\": \"larpcity\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Manager_FoldersRegisteredBeforeMultiRuntimeAreDetectedWhenListed()
    {
        LocalLarpInstallation city = await RegisterLocalCityFolderAsync("larp-v1.3.0-windows-FULL");
        string legacyJson = $$"""[ { "Id": "{{city.Id}}", "RootPath": {{System.Text.Json.JsonSerializer.Serialize(city.RootPath)}} } ]""";
        await File.WriteAllTextAsync(_paths.ExternalRuntimesFilePath, legacyJson);

        LocalLarpInstallation listed = Assert.Single((await _manager.GetInstallationsAsync()).Value);

        Assert.Equal((RuntimeIds.LarpCity, "windows-nvidia"), (listed.RuntimeId, listed.ChannelId));
    }

    [Fact]
    public async Task Manager_ValidatesLocalFoldersAgainstTheDetectedRuntimesLayout()
    {
        string root = Path.Combine(_tempDir, "external", "Larp");
        Directory.CreateDirectory(Path.Combine(root, "bin", "shader-replace"));
        await File.WriteAllTextAsync(Path.Combine(root, "bin", "larp.exe"), "city");
        await File.WriteAllTextAsync(Path.Combine(root, "FRAME-GENERATION.md"), "fg");
        await File.WriteAllTextAsync(Path.Combine(root, "settings.ini"), "lang = en"); // LarpCity metadata; no BUILD.txt

        Result<LocalLarpInstallation> accepted = await _manager.RegisterExternalInstallationAsync(root);
        Assert.True(accepted.IsSuccess, accepted.Error?.Message);

        File.Delete(Path.Combine(root, "settings.ini"));
        Result<LocalLarpInstallation> refused = await _manager.RegisterExternalInstallationAsync(root);
        Assert.Equal("runtime.package_incomplete", refused.Error?.Code);
        Assert.Contains("settings.ini", refused.Error!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Runner_GivesEachManagedRuntimeItsOwnCacheAndKeepsLegacyLarpAmdCache()
    {
        LocalLarpInstallation city = await InstallCityNvidiaBaseAsync();
        string legacyBin = Path.Combine(_paths.GetRuntimeDirectory("amd-4.6"), "bin");
        Directory.CreateDirectory(legacyBin);
        await File.WriteAllTextAsync(Path.Combine(legacyBin, "larp.exe"), "legacy");

        Assert.Equal(Path.Combine(_paths.CacheRootDirectory, "larpcity"), await CacheDirFor(city.Id));
        Assert.Equal(Path.Combine(_paths.CacheRootDirectory, "larp-amd"), await CacheDirFor("amd-4.6"));

        Directory.CreateDirectory(_paths.LegacyCacheDirectory);
        Assert.Equal(_paths.LegacyCacheDirectory, await CacheDirFor("amd-4.6"));
        Assert.Equal(Path.Combine(_paths.CacheRootDirectory, "larpcity"), await CacheDirFor(city.Id));
    }

    [Fact]
    public async Task Runner_AppliesUserEnvOfRuntimesThatDeclareItAboveOptionsButBelowManagedFolders()
    {
        LocalLarpInstallation city = await InstallCityNvidiaBaseAsync();
        await File.WriteAllTextAsync(Path.Combine(city.RootPath, UserEnvFile.FileName),
            "LARP_HDR=1\nLARP_DISPLAY_MODE=windowed\nLARP_DATA_DIR=C:\\elsewhere\nPATH=C:\\evil\n");
        string legacyRoot = _paths.GetRuntimeDirectory("amd-4.6");
        Directory.CreateDirectory(Path.Combine(legacyRoot, "bin"));
        await File.WriteAllTextAsync(Path.Combine(legacyRoot, "bin", "larp.exe"), "legacy");
        await File.WriteAllTextAsync(Path.Combine(legacyRoot, UserEnvFile.FileName), "LARP_HDR=1\n");
        List<string> output = [];

        ProcessStartSpec citySpec = await RunAndCaptureAsync(city.Id, output: output);
        ProcessStartSpec amdSpec = await RunAndCaptureAsync("amd-4.6");
        ProcessStartSpec withoutCatalog = await RunAndCaptureAsync(city.Id, withCatalog: false);

        Assert.Equal("1", citySpec.EnvironmentVariables!["LARP_HDR"]);
        Assert.Equal("windowed", citySpec.EnvironmentVariables["LARP_DISPLAY_MODE"]); // user.env wins over the profile
        Assert.Equal(_paths.DataDirectory, citySpec.EnvironmentVariables["LARP_DATA_DIR"]); // LL's folders win over user.env
        Assert.False(citySpec.EnvironmentVariables.ContainsKey("PATH"));
        Assert.Contains(output, static l => l.Contains("user.env", StringComparison.Ordinal) && l.Contains("3, 4", StringComparison.Ordinal));
        Assert.Equal("0", amdSpec.EnvironmentVariables!["LARP_HDR"]); // larp-amd does not declare user.env
        Assert.Equal("0", withoutCatalog.EnvironmentVariables!["LARP_HDR"]);
    }

    [Fact]
    public async Task Runner_FindsTheTitleAfterGlobalOptionsAndPassesThemThrough()
    {
        LocalLarpInstallation city = await InstallCityNvidiaBaseAsync();
        string title = Path.Combine(_tempDir, "game", LarpConfigMapper.TitleExecutableName);
        LarpInvocationPlan plan = new(["--lang", "pt-BR", "run", title, "--execute", "--", "-skipToIIS"], new Dictionary<string, string>(), new Dictionary<string, string>());

        ProcessStartSpec spec = await RunAndCaptureAsync(city.Id, plan);

        string[] args = [.. spec.Arguments];
        Assert.Equal(["--lang", "pt-BR", "run", title], args[^7..^3]);
        Assert.Equal(title, LarpConfigMapper.FindTitleExecutable(plan.Arguments));
        Assert.Null(LarpConfigMapper.FindTitleExecutable(["--lang", "pt-BR", "run"]));
    }

    private async Task<string> CacheDirFor(string installationId) =>
        (await RunAndCaptureAsync(installationId)).EnvironmentVariables!["LARP_CACHE_DIR"];

    private async Task<ProcessStartSpec> RunAndCaptureAsync(
        string installationId,
        LarpInvocationPlan? plan = null,
        bool withCatalog = true,
        List<string>? output = null)
    {
        string gameDir = Path.Combine(_tempDir, "game");
        Directory.CreateDirectory(gameDir);
        await File.WriteAllTextAsync(Path.Combine(gameDir, LarpConfigMapper.TitleExecutableName), "stub");

        IProcessExecutor executor = Substitute.For<IProcessExecutor>();
        ProcessStartSpec? spec = null;
        executor.RunAsync(Arg.Do<ProcessStartSpec>(s => spec = s), Arg.Any<IProgress<string>?>(), Arg.Any<CancellationToken>())
            .Returns(Result<ProcessExecutionResult>.Success(new ProcessExecutionResult(0, string.Empty, string.Empty)));
        LarpRunnerOptions options = OperatingSystem.IsWindows() ? new LarpRunnerOptions() : new LarpRunnerOptions("/usr/bin/wine");
        LarpProcessRunner runner = new(executor, _paths, options, _manager, withCatalog ? new JsonRuntimeCatalogService(_paths) : null);

        Result<LarpRunOutcome> run = await runner.RunAsync(
            installationId,
            plan ?? LarpConfigMapper.BuildInvocationPlan(LaunchProfile.Default, gameDir).Value,
            output is null ? null : new SyncProgress(output.Add));

        Assert.True(run.IsSuccess, run.Error?.Message);
        return spec!;
    }

    private sealed class SyncProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    private async Task<LocalLarpInstallation> InstallCityNvidiaBaseAsync(string exeContent = "nvidia-1.3.0")
    {
        Dictionary<string, string> files = CityPackage(exeContent);
        (string url, string sha) = Package($"nvidia-full-{exeContent}", files);
        Result<RuntimeInstallOutcome> result = await _updater.InstallReleaseAsync(
            Request(CityStable(("larp-v1.3.0-windows-FULL.zip", url, sha)), "windows-nvidia"));
        Assert.True(result.IsSuccess, result.Error?.Message);
        return result.Value.Installation;
    }

    private async Task<LocalLarpInstallation> RegisterLocalCityFolderAsync(string folderName)
    {
        string root = Path.Combine(_tempDir, "external", folderName);
        Directory.CreateDirectory(Path.Combine(root, "bin", "shader-replace"));
        await File.WriteAllTextAsync(Path.Combine(root, "bin", "larp.exe"), "old");
        await File.WriteAllTextAsync(Path.Combine(root, "BUILD.txt"), "LarpCity v1.3.0");
        await File.WriteAllTextAsync(Path.Combine(root, "FRAME-GENERATION.md"), "fg");

        Result<LocalLarpInstallation> registered = await _manager.RegisterExternalInstallationAsync(root);
        Assert.True(registered.IsSuccess, registered.Error?.Message);
        return registered.Value;
    }

    /// <summary>
    /// LarpCity Neo (experimental): FULL zip with a LarpNeo/ root and sha256.txt beside it. It installs under
    /// runtimes/larpcity-neo/ and uses the shared data/ like every other installation.
    /// </summary>
    [Fact]
    public async Task Full_LarpCityNeo_InstallsAndSharesTheSaves()
    {
        RuntimeManifest neo = RuntimeTestData.LoadBundled(RuntimeIds.LarpCityNeo);
        // Same top level as the real neo-t6 zip: README-NEO.txt sits beside the LarpNeo/ folder.
        (string url, string sha) = Package("neo", new Dictionary<string, string>
        {
            ["README-NEO.txt"] = "readme",
            ["LarpNeo/LarpNeo.exe"] = "frontend",
            ["LarpNeo/bin/larp.exe"] = "neo-t6",
            ["LarpNeo/bin/package.txt"] = "neo-t6",
            ["LarpNeo/BUILD.txt"] = "Build: neo-t6 (d9456f1)",
            ["LarpNeo/README-NEO.txt"] = "readme"
        });
        _texts["https://git.larpcity.xyz/sha256.txt"] = $"{sha}  larpcity-neo-t6-windows-nvidia-FULL.zip\nffff  LarpNeo/bin/larp.exe\n";
        LarpReleaseInfo t6 = new("neo-t6", "Test 6", DateTimeOffset.UtcNow, string.Empty,
            [
                new ReleaseAssetInfo("larpcity-neo-t6-windows-nvidia-FULL.zip", 1, url),
                new ReleaseAssetInfo("sha256.txt", 1, "https://git.larpcity.xyz/sha256.txt")
            ],
            RuntimeId: RuntimeIds.LarpCityNeo);

        Result<RuntimeInstallOutcome> result = await _updater.InstallReleaseAsync(
            new RuntimeInstallRequest(neo, neo.FindChannel("windows-nvidia")!, t6, RuntimeInstallMode.Full));

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal("larpcity-neo/windows-nvidia/neo-t6", result.Value.Installation.Id);
        LocalLarpInstallation listed = Assert.Single((await _manager.GetInstallationsAsync()).Value, static i => i.RuntimeId == RuntimeIds.LarpCityNeo);
        Assert.Equal(_paths.DataDirectory, listed.DataDirectoryPath);
        Assert.Equal("neo-t6", await File.ReadAllTextAsync(listed.ExecutablePath));
        Assert.Equal(Path.Combine(listed.RootPath, "bin", "larp.exe"), listed.ExecutablePath);
        Assert.True(File.Exists(Path.Combine(listed.RootPath, "LarpNeo.exe")));
    }

    private static readonly string[] VodkaSetupFiles =
        ["D3D12/D3D12Core.dll", "dlss/nvngx_dlss.dll", "streamline/sl.interposer.dll", "fsr/amd_fidelityfx_loader_dx12.dll", "SDL3.dll"];

    /// <summary>Same top level as the real v0.5.5 <c>vodka-win64.zip</c>: no root folder, <c>vodka.exe</c> beside its folders.</summary>
    private LarpReleaseInfo VodkaRelease()
    {
        (string url, string sha) = Package("vodka", new Dictionary<string, string>
        {
            ["vodka.exe"] = "vodka-0.5.5",
            ["vodka-launcher.exe"] = "gui",
            ["README.md"] = "# VODKA",
            ["CHANGELOG.md"] = "## v0.5.5",
            ["LICENSE"] = "GPL-3.0",
            ["scripts/get-runtimes.ps1"] = "param()",
            ["licenses/D3D12MA-LICENSE.txt"] = "MIT",
            ["shader-replace/0123456789abcdef.pixel.dxil"] = "dxil"
        });
        _texts["https://github.com/vodka/SHA256SUMS.txt"] = $"{sha}  vodka-win64.zip\n";
        return new LarpReleaseInfo("v0.5.5", "v0.5.5", DateTimeOffset.UtcNow, string.Empty,
            [
                new ReleaseAssetInfo("vodka-win64.zip", 1, url),
                new ReleaseAssetInfo("SHA256SUMS.txt", 1, "https://github.com/vodka/SHA256SUMS.txt")
            ],
            RuntimeId: RuntimeIds.Vodka);
    }

    /// <summary>A stand-in for PowerShell: records the call and, when <paramref name="exitCode"/> is 0, writes the runtimes.</summary>
    private static IProcessExecutor FakeSetupScript(List<ProcessStartSpec> calls, int exitCode = 0)
    {
        IProcessExecutor executor = Substitute.For<IProcessExecutor>();
        executor.RunAsync(Arg.Any<ProcessStartSpec>(), Arg.Any<IProgress<string>?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                ProcessStartSpec spec = call.ArgAt<ProcessStartSpec>(0);
                calls.Add(spec);
                if (exitCode == 0)
                {
                    foreach (string file in VodkaSetupFiles)
                    {
                        string target = Path.Combine(spec.WorkingDirectory!, file.Replace('/', Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        File.WriteAllText(target, "dll");
                    }
                }

                return Task.FromResult(Result<ProcessExecutionResult>.Success(
                    new ProcessExecutionResult(exitCode, string.Empty, exitCode == 0 ? string.Empty
                        : "Download failed for 'https://api.nuget.org/x'\nAt get-runtimes.ps1:93 char:39\n    + FullyQualifiedErrorId : RuntimeException\n")));
            });
        return executor;
    }

    [Fact]
    public async Task Full_Vodka_RunsItsSetupScriptThenListsVodkaExe()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // the setup script only runs on Windows
        }

        RuntimeManifest vodka = RuntimeTestData.LoadBundled(RuntimeIds.Vodka);
        List<ProcessStartSpec> calls = [];
        LarpUpdateService updater = new(_client, _manager, _paths, setup: new RuntimePackageSetup(FakeSetupScript(calls)));

        Result<RuntimeInstallOutcome> result = await updater.InstallReleaseAsync(
            new RuntimeInstallRequest(vodka, vodka.Channels.Single(), VodkaRelease(), RuntimeInstallMode.Full));

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal("vodka/v0.5.5", result.Value.Installation.Id); // one channel: no channel folder
        LocalLarpInstallation listed = Assert.Single((await _manager.GetInstallationsAsync()).Value, static i => i.RuntimeId == RuntimeIds.Vodka);
        Assert.Equal(Path.Combine(listed.RootPath, "vodka.exe"), listed.ExecutablePath);
        Assert.Equal(_paths.DataDirectory, listed.DataDirectoryPath);

        ProcessStartSpec script = Assert.Single(calls);
        Assert.EndsWith("powershell.exe", script.FileName, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Path.Combine(listed.RootPath, "scripts", "get-runtimes.ps1"), script.Arguments[script.Arguments.ToList().IndexOf("-File") + 1]);
        // Windows PowerShell 5.1 leaves $PSScriptRoot empty in the script's param defaults: the folder must be passed.
        Assert.Equal(listed.RootPath, script.Arguments[script.Arguments.ToList().IndexOf("-Destination") + 1]);
        Assert.Equal(listed.RootPath, script.WorkingDirectory!.TrimEnd(Path.DirectorySeparatorChar));
        Assert.True(RuntimePackageSetup.IsComplete(listed.RootPath, vodka.PackageLayout));
    }

    [Fact]
    public async Task Setup_RunsTheScriptInWindowsPowerShellWithTheInstallFolder()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Same parameter default as VODKA's get-runtimes.ps1, which fails in Windows PowerShell 5.1 without -Destination.
        string root = Path.Combine(_tempDir, "pkg with space");
        Directory.CreateDirectory(Path.Combine(root, "scripts"));
        await File.WriteAllTextAsync(Path.Combine(root, "scripts", "get.ps1"), """
            param([string]$Destination = (Join-Path $PSScriptRoot '..'), [string[]]$Components = @('D3D12'))
            $ErrorActionPreference = 'Stop'
            New-Item -ItemType Directory -Force -Path (Join-Path $Destination 'D3D12') | Out-Null
            Set-Content -LiteralPath (Join-Path $Destination 'D3D12\D3D12Core.dll') -Value ($Components -join ',')
            Write-Host "Verified runtime files are in '$Destination'."
            """);
        RuntimePackageLayout layout = new(["vodka.exe"], [], [], Setup: new RuntimeSetupStep(
            "scripts/get.ps1", ["-Destination", RuntimeSetupStep.InstallDirectoryToken, "-Components", "D3D12,DLSS"], ["D3D12/D3D12Core.dll"]));
        List<string> output = [];

        Result result = await new RuntimePackageSetup(new SystemProcessExecutor()).EnsureAsync(root, layout, new SyncProgress(output.Add));

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal("D3D12,DLSS", (await File.ReadAllTextAsync(Path.Combine(root, "D3D12", "D3D12Core.dll"))).Trim());
        Assert.Contains(output, static l => l.StartsWith("Verified runtime files", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Full_Vodka_SetupFailure_LeavesNothingInstalled()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        RuntimeManifest vodka = RuntimeTestData.LoadBundled(RuntimeIds.Vodka);
        LarpUpdateService updater = new(_client, _manager, _paths, setup: new RuntimePackageSetup(FakeSetupScript([], exitCode: 1)));

        Result<RuntimeInstallOutcome> result = await updater.InstallReleaseAsync(
            new RuntimeInstallRequest(vodka, vodka.Channels.Single(), VodkaRelease(), RuntimeInstallMode.Full));

        Assert.True(result.IsFailure);
        Assert.Equal("runtime.setup_failed", result.Error!.Code);
        Assert.Equal("Download failed for 'https://api.nuget.org/x'", result.Error.Message); // PowerShell's message, not its last detail line
        Assert.DoesNotContain((await _manager.GetInstallationsAsync()).Value, static i => i.RuntimeId == RuntimeIds.Vodka);
        Assert.False(Directory.Exists(Path.Combine(_paths.RuntimesRootDirectory, "vodka", "v0.5.5")));
        Assert.Null((await _manager.GetActiveTagAsync()).Value);
    }

    [Fact]
    public async Task Vodka_LaunchesVodkaExeWithItsOwnFoldersAndTheMfgUnlockerDll()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        RuntimeManifest vodka = RuntimeTestData.LoadBundled(RuntimeIds.Vodka);
        LarpUpdateService updater = new(_client, _manager, _paths, setup: new RuntimePackageSetup(FakeSetupScript([])));
        RuntimeInstallOutcome installed = (await updater.InstallReleaseAsync(
            new RuntimeInstallRequest(vodka, vodka.Channels.Single(), VodkaRelease(), RuntimeInstallMode.Full))).Value;
        string root = installed.Installation.RootPath;
        string mfg = Path.Combine(root, "mfg", "MFGUnlocker.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(mfg)!);
        await File.WriteAllTextAsync(mfg, "dll");
        string gameDir = Path.Combine(_tempDir, "game");
        Directory.CreateDirectory(gameDir);
        LarpInvocationPlan plan = LarpConfigMapper.BuildInvocationPlan(LaunchProfile.Default with { MfgUnlocker = true }, gameDir).Value;

        ProcessStartSpec spec = await RunAndCaptureAsync(installed.Installation.Id, plan);

        Assert.Equal(Path.Combine(root, "vodka.exe"), spec.FileName);
        Assert.Equal("run", spec.Arguments[0]);
        Assert.Contains("--execute", spec.Arguments);
        Assert.Equal(_paths.DataDirectory, spec.EnvironmentVariables!["LARP_DATA_DIR"]);
        Assert.Equal(Path.Combine(root, "dlss"), spec.EnvironmentVariables["LARP_DLSS_PATH"]);
        Assert.Equal(mfg, spec.EnvironmentVariables["LARP_MFG_UNLOCKER"]);
    }

    [Fact]
    public async Task LocalVodkaFolder_IsDetectedAndUsesVodkaExe()
    {
        string root = Path.Combine(_tempDir, "vodka-win64");
        Directory.CreateDirectory(Path.Combine(root, "shader-replace"));
        await File.WriteAllTextAsync(Path.Combine(root, "vodka.exe"), "vodka");
        await File.WriteAllTextAsync(Path.Combine(root, "vodka-launcher.exe"), "gui");
        await File.WriteAllTextAsync(Path.Combine(root, "README.md"), "# VODKA");

        Result<LocalLarpInstallation> registered = await _manager.RegisterExternalInstallationAsync(root);

        Assert.True(registered.IsSuccess, registered.Error?.Message);
        Assert.Equal(RuntimeIds.Vodka, registered.Value.RuntimeId);
        Assert.Equal(Path.Combine(root, "vodka.exe"), registered.Value.ExecutablePath);
        Assert.Contains((await _manager.GetInstallationsAsync()).Value, i => i.Id == registered.Value.Id);
    }

    /// <summary>Same assets as the real MiniXS v2.1.2 release: the bare program and its <c>sha256sum</c> line.</summary>
    private LarpReleaseInfo MiniXsRelease(string tag = "v2.1.2", string? publishedDigest = null)
    {
        string file = Path.Combine(_tempDir, "dl", $"MiniXS-{tag}.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, $"minixs-{tag}");
        string sha = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
        string url = $"https://github.com/Androtim/MiniXS/releases/download/{tag}/MiniXS.exe";
        string shaUrl = url + ".sha256";
        _downloads[url] = file;
        _texts[shaUrl] = $"{publishedDigest ?? sha}  MiniXS.exe\n";
        return new LarpReleaseInfo(tag, tag, DateTimeOffset.UtcNow, string.Empty,
            [new ReleaseAssetInfo("MiniXS.exe", 1, url), new ReleaseAssetInfo("MiniXS.exe.sha256", 1, shaUrl)],
            RuntimeId: RuntimeIds.MiniXS);
    }

    /// <summary>A stand-in for <c>MiniXS.exe get-d3d12</c>: records the call and writes the Agility SDK beside the program.</summary>
    private static IProcessExecutor FakeGetD3d12(List<ProcessStartSpec> calls, int exitCode = 0)
    {
        IProcessExecutor executor = Substitute.For<IProcessExecutor>();
        executor.RunAsync(Arg.Any<ProcessStartSpec>(), Arg.Any<IProgress<string>?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                ProcessStartSpec spec = call.ArgAt<ProcessStartSpec>(0);
                calls.Add(spec);
                if (exitCode == 0)
                {
                    string dll = Path.Combine(spec.WorkingDirectory!, "D3D12", "D3D12Core.dll");
                    Directory.CreateDirectory(Path.GetDirectoryName(dll)!);
                    File.WriteAllText(dll, "agility");
                }

                return Task.FromResult(Result<ProcessExecutionResult>.Success(new ProcessExecutionResult(
                    exitCode,
                    string.Empty,
                    exitCode == 0 ? string.Empty : "Downloading Microsoft.Direct3D.D3D12 1.620.2\nError: get-d3d12 helper script exited with status 1\n")));
            });
        return executor;
    }

    [Fact]
    public async Task Full_MiniXS_InstallsTheBareExeRunsItsOwnGetD3d12AndLaunchesIt()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // the setup step only runs on Windows
        }

        RuntimeManifest minixs = RuntimeTestData.LoadBundled(RuntimeIds.MiniXS);
        List<ProcessStartSpec> calls = [];
        LarpUpdateService updater = new(_client, _manager, _paths, setup: new RuntimePackageSetup(FakeGetD3d12(calls)));

        Result<RuntimeInstallOutcome> result = await updater.InstallReleaseAsync(
            new RuntimeInstallRequest(minixs, minixs.FindChannel("windows")!, MiniXsRelease(), RuntimeInstallMode.Full));

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal("minixs/v2.1.2", result.Value.Installation.Id);
        string root = result.Value.Installation.RootPath;
        Assert.Equal(Path.Combine(root, "MiniXS.exe"), result.Value.Installation.ExecutablePath);
        Assert.Equal("minixs-v2.1.2", await File.ReadAllTextAsync(Path.Combine(root, "MiniXS.exe")));

        // The program itself, not PowerShell, finishes the installation.
        ProcessStartSpec setup = Assert.Single(calls);
        Assert.Equal(Path.Combine(root, "MiniXS.exe"), setup.FileName);
        Assert.Equal(["get-d3d12"], setup.Arguments);
        Assert.Equal(root, setup.WorkingDirectory!.TrimEnd(Path.DirectorySeparatorChar));
        Assert.True(RuntimePackageSetup.IsComplete(root, minixs.PackageLayout));

        ProcessStartSpec launch = await RunAndCaptureAsync(result.Value.Installation.Id);
        Assert.Equal(Path.Combine(root, "MiniXS.exe"), launch.FileName);
        Assert.Contains("run", launch.Arguments);
        Assert.Contains("--execute", launch.Arguments);
        Assert.Equal(_paths.DataDirectory, launch.EnvironmentVariables!["LARP_DATA_DIR"]);
    }

    [Fact]
    public async Task Full_MiniXS_RefusesAProgramWhoseSha256DoesNotMatch()
    {
        RuntimeManifest minixs = RuntimeTestData.LoadBundled(RuntimeIds.MiniXS);
        List<ProcessStartSpec> calls = [];
        LarpUpdateService updater = new(_client, _manager, _paths, setup: new RuntimePackageSetup(FakeGetD3d12(calls)));

        Result<RuntimeInstallOutcome> result = await updater.InstallReleaseAsync(new RuntimeInstallRequest(
            minixs, minixs.FindChannel("windows")!, MiniXsRelease(publishedDigest: new string('0', 64)), RuntimeInstallMode.Full));

        Assert.True(result.IsFailure);
        Assert.Empty(calls); // nothing unverified is ever run
        Assert.DoesNotContain((await _manager.GetInstallationsAsync()).Value, static i => i.RuntimeId == RuntimeIds.MiniXS);
    }

    [Fact]
    public async Task Full_MiniXS_FailedGetD3d12_LeavesNothingInstalledAndGivesTheProgramsReason()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        RuntimeManifest minixs = RuntimeTestData.LoadBundled(RuntimeIds.MiniXS);
        LarpUpdateService updater = new(_client, _manager, _paths, setup: new RuntimePackageSetup(FakeGetD3d12([], exitCode: 1)));

        Result<RuntimeInstallOutcome> result = await updater.InstallReleaseAsync(
            new RuntimeInstallRequest(minixs, minixs.FindChannel("windows")!, MiniXsRelease(), RuntimeInstallMode.Full));

        Assert.True(result.IsFailure);
        Assert.Equal("runtime.setup_failed", result.Error!.Code);
        Assert.Equal("Error: get-d3d12 helper script exited with status 1", result.Error.Message);
        Assert.False(Directory.Exists(Path.Combine(_paths.RuntimesRootDirectory, "minixs", "v2.1.2")));
    }

    [Theory]
    [InlineData("larp.zip.txt")]
    [InlineData("..\\MiniXS.exe")]
    [InlineData("bin/MiniXS.exe")]
    [InlineData(".exe")]
    public void UnpackPackage_RefusesNamesThatAreNoZipOrPlainProgram(string name)
    {
        string file = Path.Combine(_tempDir, "pkg.bin");
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(file, "x");

        Result unpacked = LarpUpdateService.UnpackPackage(file, name, Path.Combine(_tempDir, "out"));

        Assert.True(unpacked.IsFailure);
        Assert.Equal("runtime.package_invalid", unpacked.Error!.Code);
    }

    [Fact]
    public async Task LocalMiniXsFolder_WithOnlyTheProgram_IsDetectedAsMiniXS()
    {
        string root = Path.Combine(_tempDir, "MiniXS v2.1.2");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "MiniXS.exe"), "minixs");

        Result<LocalLarpInstallation> registered = await _manager.RegisterExternalInstallationAsync(root);

        Assert.True(registered.IsSuccess, registered.Error?.Message);
        Assert.Equal(RuntimeIds.MiniXS, registered.Value.RuntimeId);
        Assert.Equal("windows", registered.Value.ChannelId);
        Assert.Equal(Path.Combine(root, "MiniXS.exe"), registered.Value.ExecutablePath);
    }

    [Fact]
    public async Task LocalFolders_UseTheSharedSavesAndKeepTheirOwnOptions()
    {
        LocalLarpInstallation local = await RegisterLocalCityFolderAsync("larp-v1.3.0-windows-FULL");

        LocalLarpInstallation listed = Assert.Single((await _manager.GetInstallationsAsync()).Value, i => i.Id == local.Id);
        Assert.Equal(_paths.DataDirectory, local.DataDirectoryPath);
        Assert.Equal(_paths.DataDirectory, listed.DataDirectoryPath);
        Assert.Equal(Path.Combine(local.RootPath, "data", "options.ini"), listed.OptionsIniPath);
    }

    [Fact]
    public async Task AdoptLocalSaves_CopiesTheNewestLocalSavesOnceAndLeavesTheFoldersAlone()
    {
        LocalLarpInstallation older = await RegisterLocalCityFolderAsync("older");
        LocalLarpInstallation newer = await RegisterLocalCityFolderAsync("newer");
        string olderSave = await WriteLocalAsync(older, "data/7952987A/saves/slot/0", "OLD", DateTime.UtcNow.AddDays(-2));
        string newerSave = await WriteLocalAsync(newer, "data/7952987A/saves/slot/0", "NEW", DateTime.UtcNow.AddHours(-1));
        await WriteLocalAsync(newer, "data/7952987A/settings.ini", "fps=60", DateTime.UtcNow);
        await WriteLocalAsync(newer, "data/cache/huge.bin", "cache", DateTime.UtcNow);
        Directory.CreateDirectory(_paths.DataDirectory);
        await File.WriteAllTextAsync(Path.Combine(_paths.DataDirectory, "options.ini"), "kept");

        Result<AdoptedLocalSaves?> first = await _manager.AdoptLocalSavesAsync();
        Result<AdoptedLocalSaves?> second = await _manager.AdoptLocalSavesAsync();

        Assert.True(first.IsSuccess, first.Error?.Message);
        Assert.Equal("newer", first.Value?.FolderName);
        Assert.Equal(2, first.Value?.FileCount);
        Assert.Null(second.Value); // the shared folder has saves now: never copied again
        Assert.Equal("NEW", await File.ReadAllTextAsync(Path.Combine(_paths.DataDirectory, "7952987A", "saves", "slot", "0")));
        Assert.Equal("fps=60", await File.ReadAllTextAsync(Path.Combine(_paths.DataDirectory, "7952987A", "settings.ini")));
        Assert.Equal("kept", await File.ReadAllTextAsync(Path.Combine(_paths.DataDirectory, "options.ini")));
        Assert.False(Directory.Exists(Path.Combine(_paths.DataDirectory, "cache")));
        Assert.False(Directory.Exists(Path.Combine(_paths.WorkspaceDirectory, "data.adopting")));
        Assert.Equal("OLD", await File.ReadAllTextAsync(olderSave));
        Assert.Equal("NEW", await File.ReadAllTextAsync(newerSave));
    }

    [Fact]
    public async Task AdoptLocalSaves_DoesNothingWithoutLocalSaves()
    {
        await RegisterLocalCityFolderAsync("no-saves");

        Result<AdoptedLocalSaves?> result = await _manager.AdoptLocalSavesAsync();

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task DiskUsage_LocalFolder_SplitsItsOwnCacheFromTheProgram()
    {
        LocalLarpInstallation local = await RegisterLocalCityFolderAsync("sized");
        string cacheFile = Path.Combine(local.RootPath, "cache", "pipelines", "blob.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
        await File.WriteAllBytesAsync(cacheFile, new byte[4096]);
        long everything = Directory.EnumerateFiles(local.RootPath, "*", SearchOption.AllDirectories).Sum(static f => new FileInfo(f).Length);

        Result<InstallationDiskUsage> usage = await _manager.GetInstallationDiskUsageAsync(local);

        Assert.True(usage.IsSuccess, usage.Error?.Message);
        Assert.Equal(4096, usage.Value.ShaderCacheBytes);
        Assert.Equal(everything - 4096, usage.Value.ProgramBytes);
        Assert.False(usage.Value.IsShaderCacheShared);
    }

    [Fact]
    public async Task DiskUsage_ManagedInstallations_CountTheirRuntimesSharedCache()
    {
        LocalLarpInstallation city = await InstallCityNvidiaBaseAsync();
        string cacheFile = Path.Combine(_paths.GetRuntimeCacheDirectory(RuntimeIds.LarpCity), "shaders.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
        await File.WriteAllBytesAsync(cacheFile, new byte[2048]);
        string otherRuntimeCache = Path.Combine(_paths.GetRuntimeCacheDirectory(RuntimeIds.Vodka), "shaders.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(otherRuntimeCache)!);
        await File.WriteAllBytesAsync(otherRuntimeCache, new byte[999]);
        long folder = Directory.EnumerateFiles(city.RootPath, "*", SearchOption.AllDirectories).Sum(static f => new FileInfo(f).Length);

        Result<InstallationDiskUsage> usage = await _manager.GetInstallationDiskUsageAsync(city);

        Assert.True(usage.IsSuccess, usage.Error?.Message);
        Assert.Equal(folder, usage.Value.ProgramBytes);
        Assert.Equal(2048, usage.Value.ShaderCacheBytes); // only LarpCity's cache, not another runtime's
        Assert.True(usage.Value.IsShaderCacheShared);
    }

    private static async Task<string> WriteLocalAsync(LocalLarpInstallation local, string relative, string content, DateTime writtenUtc)
    {
        string path = Path.Combine(local.RootPath, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content);
        File.SetLastWriteTimeUtc(path, writtenUtc);
        return path;
    }

    [Fact]
    public async Task Full_ReplaceBaseInstallation_RemovesOldVersionAfterSuccess_AndKeepsData()
    {
        (string fullUrl, string fullSha) = Package("larp-v1.3.0-windows-FULL", CityPackage("v1.3.0"));
        Result<RuntimeInstallOutcome> v130 = await _updater.InstallReleaseAsync(Request(CityStable(("larp-v1.3.0-windows-FULL.zip", fullUrl, fullSha)), "windows-nvidia"));
        Assert.True(v130.IsSuccess);
        await File.WriteAllTextAsync(Path.Combine(_paths.DataDirectory, "save.dat"), "keep-me");

        (string nextUrl, string nextSha) = Package("larp-v1.3.1-windows-FULL", CityPackage("v1.3.1"));
        LarpReleaseInfo v131Release = Release("v1.3.1", false, ("larp-v1.3.1-windows-FULL.zip", nextUrl, nextSha));

        Result<RuntimeInstallOutcome> v131 = await _updater.InstallReleaseAsync(
            new RuntimeInstallRequest(_city, _city.FindChannel("windows-nvidia")!, v131Release, RuntimeInstallMode.Full, v130.Value.Installation.Id, ReplaceBaseInstallation: true));

        Assert.True(v131.IsSuccess, v131.Error?.Message);
        IReadOnlyList<LocalLarpInstallation> all = (await _manager.GetInstallationsAsync()).Value;
        LocalLarpInstallation single = Assert.Single(all);
        Assert.Equal("larpcity/windows-nvidia/v1.3.1", single.Id);
        Assert.False(Directory.Exists(v130.Value.Installation.RootPath));
        Assert.Equal("keep-me", await File.ReadAllTextAsync(Path.Combine(_paths.DataDirectory, "save.dat")));
    }

    [Fact]
    public async Task IncrementalUpdate_ReplaceBaseInstallation_OverlaysBaseAndRenamesToNewVersion()
    {
        (string fullUrl, string fullSha) = Package("larp-v1.3.0-windows-FULL", CityPackage("v1.3.0"));
        Result<RuntimeInstallOutcome> v130 = await _updater.InstallReleaseAsync(Request(CityStable(("larp-v1.3.0-windows-FULL.zip", fullUrl, fullSha)), "windows-nvidia"));
        Assert.True(v130.IsSuccess);
        await File.WriteAllTextAsync(Path.Combine(v130.Value.Installation.RootPath, "user.env"), "LARP_HDR=1");

        (string updUrl, string updSha) = Package("larp-v1.3.1-windows-UPDATE", new() { ["Larp/bin/larp.exe"] = "v1.3.1-upd" });
        LarpReleaseInfo v131Release = Release("v1.3.1", false, ("larp-v1.3.1-windows-UPDATE.zip", updUrl, updSha));

        Result<RuntimeInstallOutcome> v131 = await _updater.InstallReleaseAsync(
            new RuntimeInstallRequest(_city, _city.FindChannel("windows-nvidia")!, v131Release, RuntimeInstallMode.IncrementalUpdate, v130.Value.Installation.Id, ReplaceBaseInstallation: true));

        Assert.True(v131.IsSuccess, v131.Error?.Message);
        IReadOnlyList<LocalLarpInstallation> all = (await _manager.GetInstallationsAsync()).Value;
        LocalLarpInstallation single = Assert.Single(all);
        Assert.Equal("larpcity/windows-nvidia/v1.3.1", single.Id);
        Assert.False(Directory.Exists(v130.Value.Installation.RootPath));
        Assert.Equal("v1.3.1-upd", await ReadAsync(single, "bin", "larp.exe"));
        Assert.Equal("launcher", await ReadAsync(single, "bin", "launch.ps1"));
        Assert.Equal("LARP_HDR=1", await ReadAsync(single, "user.env"));
    }

    private RuntimeInstallRequest Request(
        LarpReleaseInfo release,
        string channelId,
        RuntimeInstallMode mode = RuntimeInstallMode.Full,
        string? baseId = null,
        bool allowInPlace = false) =>
        new(_city, _city.FindChannel(channelId)!, release, mode, baseId, allowInPlace);

    /// <summary>The v1.3.0 release with every real asset; the given ones are downloadable.</summary>
    private static LarpReleaseInfo CityStable((string Name, string Url, string? Digest) available, string? notesDigest = null)
    {
        string body = notesDigest is null
            ? "> - **Shader cache impact: NONE.**"
            : $"> - **Shader cache impact: NONE.**\n\n### Checksums (SHA-256)\n```\n{available.Name}    {notesDigest}\n```";
        LarpReleaseInfo template = RuntimeTestData.LarpCityStable130;
        ReleaseAssetInfo[] assets = [.. template.Assets.Select(a => a.Name == available.Name
            ? new ReleaseAssetInfo(a.Name, 1, available.Url, available.Digest)
            : a)];
        return template with { BodyMarkdown = body, Assets = assets };
    }

    private static LarpReleaseInfo Release(string tag, bool prerelease, params (string Name, string Url, string? Digest)[] assets) =>
        new(tag, tag, DateTimeOffset.UtcNow, string.Empty,
            [.. assets.Select(static a => new ReleaseAssetInfo(a.Name, 1, a.Url, a.Digest))], prerelease, RuntimeIds.LarpCity);

    private static Dictionary<string, string> CityPackage(string exeContent) => new()
    {
        ["Larp/bin/larp.exe"] = exeContent,
        ["Larp/bin/launch.ps1"] = "launcher",
        ["Larp/bin/shader-replace/readme.txt"] = "x",
        ["Larp/BUILD.txt"] = "LarpCity v1.3.0",
        ["Larp/FRAME-GENERATION.md"] = "fg"
    };

    /// <summary>
    /// The real VIctory Bogdy v2.5.0 release shape: the package zip split byte for byte into numbered parts (listed out of
    /// order), <c>SHA256SUMS.txt</c> naming the joined zip, and a loose <c>victory-amd.exe</c> LL must not pick.
    /// </summary>
    private LarpReleaseInfo VictoryRelease(int parts = 3, string? publishedDigest = null, Action<List<byte[]>>? tamper = null)
    {
        const string zipName = "victory-bogdy-v2.5.0-windows-x64-x86-64-v3.zip";
        (string url, string sha) = Package("victory", new Dictionary<string, string>
        {
            ["victory-amd.exe"] = "victory-2.5.0",
            ["build-info.json"] = "{\"cpuTarget\": \"x86-64-v3\"}",
            ["scripts/PLAY_AMD.ps1"] = "param([string]$GameDirectory)",
            ["scripts/ENV_AMD.ps1"] = "function Set-BogdyEngineEnvironment {}",
            ["D3D12/D3D12Core.dll"] = "agility",
            ["fsr/amd_fidelityfx_loader_dx12.dll"] = "fsr",
            ["PLAY.cmd"] = "@echo off"
        });
        byte[] bytes = File.ReadAllBytes(_downloads[url]);
        int size = (bytes.Length + parts - 1) / parts;
        List<byte[]> chunks = [.. Enumerable.Range(0, parts).Select(i => bytes.Skip(i * size).Take(size).ToArray())];
        tamper?.Invoke(chunks);

        List<ReleaseAssetInfo> assets = [];
        for (int i = chunks.Count - 1; i >= 0; i--)
        {
            string partName = $"{zipName}.{i + 1:000}";
            string file = Path.Combine(_tempDir, "packages", $"{partName}-{Guid.NewGuid():N}");
            File.WriteAllBytes(file, chunks[i]);
            string partUrl = $"https://git.victorybogdy.com/download/v2.5.0/{partName}";
            _downloads[partUrl] = file;
            assets.Add(new ReleaseAssetInfo(partName, chunks[i].Length, partUrl));
        }

        _texts["https://git.victorybogdy.com/download/v2.5.0/SHA256SUMS.txt"] = $"{publishedDigest ?? sha}  {zipName}\n{new string('c', 64)}  victory-amd.exe\n";
        assets.Add(new ReleaseAssetInfo("SHA256SUMS.txt", 195, "https://git.victorybogdy.com/download/v2.5.0/SHA256SUMS.txt"));
        assets.Add(new ReleaseAssetInfo("victory-amd.exe", 30106624, "https://git.victorybogdy.com/download/v2.5.0/victory-amd.exe"));
        return new LarpReleaseInfo("v2.5.0", "VIctory Bogdy V2.5.0", DateTimeOffset.UtcNow, string.Empty, assets, RuntimeId: RuntimeIds.VictoryBogdy);
    }

    [Fact]
    public async Task Full_VictoryBogdy_JoinsTheNumberedPartsVerifiesTheJoinedZipAndInstalls()
    {
        RuntimeManifest victory = RuntimeTestData.LoadBundled(RuntimeIds.VictoryBogdy);
        List<double> progress = [];

        Result<RuntimeInstallOutcome> result = await _updater.InstallReleaseAsync(
            new RuntimeInstallRequest(victory, victory.Channels[0], VictoryRelease(parts: 4), RuntimeInstallMode.Full),
            new SyncDoubleProgress(progress.Add));

        Assert.True(result.IsSuccess, result.Error?.Message);
        LocalLarpInstallation installed = result.Value.Installation;
        Assert.Equal("victory-bogdy/v2.5.0", installed.Id);
        Assert.Equal(Path.Combine(installed.RootPath, "victory-amd.exe"), installed.ExecutablePath);
        Assert.Equal("victory-2.5.0", await File.ReadAllTextAsync(installed.ExecutablePath));
        Assert.True(File.Exists(Path.Combine(installed.RootPath, "scripts", "PLAY_AMD.ps1")));
        Assert.Equal("victory-bogdy-v2.5.0-windows-x64-x86-64-v3.zip", result.Value.PackageAssetName);
        Assert.Equal(_paths.DataDirectory, installed.DataDirectoryPath);
        Assert.Equal(1.0, progress[^1]);
        Assert.Equal(progress.Order(), progress); // never goes back between parts
        Assert.False(Directory.Exists(_paths.StagingDirectory) && Directory.EnumerateFileSystemEntries(_paths.StagingDirectory).Any());
    }

    [Fact]
    public async Task Full_VictoryBogdy_RefusesWhenAPartIsDamaged()
    {
        RuntimeManifest victory = RuntimeTestData.LoadBundled(RuntimeIds.VictoryBogdy);
        LarpReleaseInfo release = VictoryRelease(tamper: static chunks => chunks[1][0] ^= 0xFF);

        Result<RuntimeInstallOutcome> result = await _updater.InstallReleaseAsync(
            new RuntimeInstallRequest(victory, victory.Channels[0], release, RuntimeInstallMode.Full));

        Assert.True(result.IsFailure);
        Assert.DoesNotContain((await _manager.GetInstallationsAsync()).Value, static i => i.RuntimeId == RuntimeIds.VictoryBogdy);
    }

    [Fact]
    public async Task VictoryBogdy_StartsThroughItsOwnScriptWithLLsFolders()
    {
        RuntimeManifest victory = RuntimeTestData.LoadBundled(RuntimeIds.VictoryBogdy);
        Result<RuntimeInstallOutcome> installed = await _updater.InstallReleaseAsync(
            new RuntimeInstallRequest(victory, victory.Channels[0], VictoryRelease(), RuntimeInstallMode.Full));
        Assert.True(installed.IsSuccess, installed.Error?.Message);
        string root = installed.Value.Installation.RootPath;

        string gameDir = Path.Combine(_tempDir, "game");
        Directory.CreateDirectory(gameDir);
        await File.WriteAllTextAsync(Path.Combine(gameDir, LarpConfigMapper.TitleExecutableName), "stub");
        IProcessExecutor executor = Substitute.For<IProcessExecutor>();
        ProcessStartSpec? spec = null;
        executor.RunAsync(Arg.Do<ProcessStartSpec>(s => spec = s), Arg.Any<IProgress<string>?>(), Arg.Any<CancellationToken>())
            .Returns(Result<ProcessExecutionResult>.Success(new ProcessExecutionResult(0, string.Empty, string.Empty)));
        LarpProcessRunner runner = new(executor, _paths, new LarpRunnerOptions("/usr/bin/wine"), _manager, new JsonRuntimeCatalogService(_paths));

        Result<LarpRunOutcome> run = await runner.RunAsync(
            installed.Value.Installation.Id,
            LarpConfigMapper.BuildInvocationPlan(LaunchProfile.Default, gameDir).Value);

        if (!OperatingSystem.IsWindows())
        {
            // The script is a Windows start: never handed to the Wine wrapper as if it were larp.exe.
            Assert.True(run.IsFailure);
            Assert.Equal("runner.script_launch_unsupported", run.Error!.Code);
            Assert.Null(spec);
            return;
        }

        if (PowerShellLocator.Find(RuntimeScriptShell.PowerShell7) is null)
        {
            Assert.Equal("runner.pwsh_missing", run.Error?.Code);
            return;
        }

        Assert.True(run.IsSuccess, run.Error?.Message);
        Assert.EndsWith("pwsh.exe", spec!.FileName, StringComparison.OrdinalIgnoreCase);
        string[] args = [.. spec.Arguments];
        Assert.Equal(Path.Combine(root, "scripts", "PLAY_AMD.ps1"), args[Array.IndexOf(args, "-File") + 1]);
        Assert.Equal(gameDir, args[Array.IndexOf(args, "-GameDirectory") + 1]);
        Assert.Equal(_paths.DataDirectory.TrimEnd(Path.DirectorySeparatorChar), args[Array.IndexOf(args, "-DataDirectory") + 1]);
        Assert.Equal(_paths.GetRuntimeCacheDirectory(RuntimeIds.VictoryBogdy).TrimEnd(Path.DirectorySeparatorChar), args[Array.IndexOf(args, "-CacheDirectory") + 1]);
        Assert.Equal(root, spec.WorkingDirectory!.TrimEnd(Path.DirectorySeparatorChar));
    }

    private sealed class SyncDoubleProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    /// <summary>Writes a zip with the given entries, registers it for download and returns its URL and SHA-256.</summary>
    private (string Url, string Sha256) Package(string name, Dictionary<string, string> entries)
    {
        string dir = Path.Combine(_tempDir, "packages");
        Directory.CreateDirectory(dir);
        string zipPath = Path.Combine(dir, $"{name}-{Guid.NewGuid():N}.zip");
        using (ZipArchive zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            foreach ((string entryName, string content) in entries)
            {
                using StreamWriter writer = new(zip.CreateEntry(entryName).Open(), Encoding.UTF8);
                writer.Write(content);
            }
        }

        string url = $"https://example.invalid/{Path.GetFileName(zipPath)}";
        _downloads[url] = zipPath;
        return (url, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(zipPath))));
    }

    private static Task<string> ReadAsync(LocalLarpInstallation installation, params string[] relative) =>
        File.ReadAllTextAsync(Path.Combine([installation.RootPath, .. relative]));
}
