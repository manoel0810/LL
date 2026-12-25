using System.IO.Compression;
using System.Security.Cryptography;
using LL.App.Services;
using LL.App.ViewModels;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Localization;
using LL.Core.Updates;
using LL.Infrastructure.DependencyInjection;
using LL.Infrastructure.System;
using LL.Infrastructure.Updates;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace LL.Tests.Updates;

public sealed class BeyoundLarpInstallerTests
{
    [Fact]
    public void SelectLatest_PicksHighestBeyoundLarpRelease_AndIgnoresLlTags()
    {
        IReadOnlyList<LarpReleaseInfo> releases =
        [
            new(
                "v0.7.0",
                "LL v0.7.0",
                DateTimeOffset.UtcNow,
                "",
                [new("LL-v0.7.0-win-x64.zip", 100, "https://example.invalid/ll.zip")]),
            new(
                "beyound-larp-v0.1.0",
                "Beyound Larp v0.1.0",
                DateTimeOffset.UtcNow,
                "",
                [
                    new("beyound-larp-windows-x64.zip", 100, "https://example.invalid/bl-0.1.0-win.zip"),
                    new("beyound-larp-linux-x64.tar.gz", 100, "https://example.invalid/bl-0.1.0-linux.tar.gz"),
                    new("SHA256SUMS.txt", 191, "https://example.invalid/0.1.0/SHA256SUMS.txt")
                ]),
            new(
                "beyound-larp-v0.2.0",
                "Beyound Larp v0.2.0",
                DateTimeOffset.UtcNow,
                "",
                [
                    new("beyound-larp-windows-x64.zip", 100, "https://example.invalid/bl-0.2.0-win.zip"),
                    new("beyound-larp-linux-x64.tar.gz", 100, "https://example.invalid/bl-0.2.0-linux.tar.gz"),
                    new("SHA256SUMS.txt", 191, "https://example.invalid/0.2.0/SHA256SUMS.txt")
                ])
        ];

        SuccessorReleaseInfo? win = SuccessorReleaseSelector.SelectLatest(releases, isWindows: true);
        Assert.NotNull(win);
        Assert.Equal("beyound-larp-v0.2.0", win.TagName);
        Assert.Equal("0.2.0", win.Version);
        Assert.Equal("beyound-larp-windows-x64.zip", win.AssetName);
        Assert.Equal("https://github.com/manoel0810/LL/releases/tag/beyound-larp-v0.2.0", win.ReleaseUrl);
        Assert.Equal("https://example.invalid/0.2.0/SHA256SUMS.txt", win.ChecksumsUrl);

        SuccessorReleaseInfo? linux = SuccessorReleaseSelector.SelectLatest(releases, isWindows: false);
        Assert.NotNull(linux);
        Assert.Equal("beyound-larp-v0.2.0", linux.TagName);
        Assert.Equal("beyound-larp-linux-x64.tar.gz", linux.AssetName);
    }

    [Fact]
    public void ParseSha256Sums_ExtractsMatchingDigest_AndIgnoresInvalidEntries()
    {
        string validWinHash = new('a', 64);
        string validLinuxHash = new('b', 64);
        string sums =
            $"""
            not-a-hash beyound-larp-windows-x64.zip
            {validLinuxHash}  *beyound-larp-linux-x64.tar.gz
            {validWinHash.ToUpperInvariant()}  beyound-larp-windows-x64.zip
            """;

        Assert.Equal(validWinHash, SuccessorReleaseSelector.ParseSha256Sums(sums, "beyound-larp-windows-x64.zip"));
        Assert.Equal(validLinuxHash, SuccessorReleaseSelector.ParseSha256Sums(sums, "beyound-larp-linux-x64.tar.gz"));
        Assert.Null(SuccessorReleaseSelector.ParseSha256Sums(sums, "missing.zip"));
    }

    [Fact]
    public async Task DownloadAndInstallAsync_VerifiesSha256_ExtractsZip_AndRejectsMismatch()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ll-bl-inst-{Guid.NewGuid():N}");
        string installDir = Path.Combine(tempRoot, "installed");
        string exeName = OperatingSystem.IsWindows() ? "beyound-larp.exe" : "beyound-larp";
        try
        {
            Directory.CreateDirectory(tempRoot);
            byte[] zipBytes = CreateSingleFileZip(exeName, [1, 2, 3, 4]);
            string goodSha = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
            string badSha = new('f', 64);

            WorkspacePaths paths = new(tempRoot, Path.Combine(tempRoot, "ws"));
            IGitHubReleaseClient client = Substitute.For<IGitHubReleaseClient>();
            client.DownloadFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<double>?>(), Arg.Any<CancellationToken>())
                .Returns(callInfo =>
                {
                    string dest = callInfo.ArgAt<string>(1);
                    File.WriteAllBytes(dest, zipBytes);
                    return Task.FromResult(Result.Success());
                });

            BeyoundLarpInstallerService installer = new(
                client,
                paths,
                installDirectoryOverride: () => installDir);

            // Bad checksum must fail without installing the executable.
            SuccessorReleaseInfo badRelease = new(
                "beyound-larp-v0.1.0",
                "0.1.0",
                SuccessorReleaseSelector.DefaultReleaseUrl,
                "beyound-larp-windows-x64.zip",
                "https://example.invalid/bl.zip",
                badSha,
                null);

            Result<SuccessorInstallOutcome> failed = await installer.DownloadAndInstallAsync(badRelease);
            Assert.True(failed.IsFailure);
            Assert.False(File.Exists(Path.Combine(installDir, exeName)));

            // Valid checksum via SHA256SUMS.txt succeeds and installs executable.
            client.DownloadTextAsync("https://example.invalid/SHA256SUMS.txt", Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result<string>.Success($"{goodSha}  beyound-larp-windows-x64.zip\n")));

            SuccessorReleaseInfo goodRelease = badRelease with
            {
                Sha256Digest = null,
                ChecksumsUrl = "https://example.invalid/SHA256SUMS.txt"
            };

            Result<SuccessorInstallOutcome> ok = await installer.DownloadAndInstallAsync(goodRelease);
            Assert.True(ok.IsSuccess);
            Assert.Equal(goodSha, ok.Value.Sha256);
            Assert.True(File.Exists(ok.Value.ExecutablePath));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task MainWindowViewModel_OpensMigrationNotice_AndPersistsDismissal()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string tempWs = Path.Combine(Path.GetTempPath(), $"ll-mig-notice-{Guid.NewGuid():N}");
        try
        {
            UserSettings initial = UserSettings.Default with
            {
                FirstRunWizardCompleted = true,
                GameExecutablePath = @"C:\Game\Title.exe",
                BeyoundLarpNoticeDismissed = false
            };

            using (ServiceProvider sp1 = BuildTestProvider(repoRoot, tempWs, initial))
            {
                MainWindowViewModel vm1 = sp1.GetRequiredService<MainWindowViewModel>();
                await vm1.InitializeAsync();

                Assert.True(vm1.IsMigrationNoticeOpen);

                vm1.MigrationDontShowAgain = true;
                vm1.DismissMigrationNotice();
                Assert.False(vm1.IsMigrationNoticeOpen);

                LauncherStateStore store1 = sp1.GetRequiredService<LauncherStateStore>();
                await store1.SaveUserSettingsAsync();
            }

            using (ServiceProvider sp2 = BuildTestProvider(repoRoot, tempWs, null))
            {
                MainWindowViewModel vm2 = sp2.GetRequiredService<MainWindowViewModel>();
                await vm2.InitializeAsync();

                Assert.False(vm2.IsMigrationNoticeOpen);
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

    private static ServiceProvider BuildTestProvider(string repoRoot, string tempWs, UserSettings? seed)
    {
        WorkspacePaths paths = new(repoRoot, tempWs);
        ServiceCollection services = new();
        services.AddLlServices(paths);

        IRuntimeCatalogSyncService fakeSync = Substitute.For<IRuntimeCatalogSyncService>();
        fakeSync.SyncAsync(Arg.Any<CancellationToken>())
            .Returns(Result<RuntimeCatalogSyncOutcome>.Success(new RuntimeCatalogSyncOutcome(0, 0, [])));
        services.AddSingleton(fakeSync);

        ILarpUpdateService fakeUpdater = Substitute.For<ILarpUpdateService>();
        fakeUpdater.FetchReleasesAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Success([]));
        fakeUpdater.FetchReleasesAsync(Arg.Any<LL.Core.Runtimes.RuntimeManifest>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<LarpReleaseInfo>>.Success([]));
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

        ServiceProvider provider = services.BuildServiceProvider();
        if (seed is not null)
        {
            provider.GetRequiredService<IUserSettingsStore>().SaveAsync(seed).GetAwaiter().GetResult();
        }

        ILocalizationService loc = provider.GetRequiredService<ILocalizationService>();
        Result<IReadOnlyList<LocaleCatalog>> loaded = provider.GetRequiredService<ILocaleLoader>().LoadAllAsync().GetAwaiter().GetResult();
        if (loaded.IsSuccess)
        {
            loc.LoadCatalogs(loaded.Value);
        }

        return provider;
    }

    private static byte[] CreateSingleFileZip(string entryName, byte[] content)
    {
        using MemoryStream ms = new();
        using (ZipArchive archive = new(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry entry = archive.CreateEntry(entryName);
            using Stream s = entry.Open();
            s.Write(content);
        }

        return ms.ToArray();
    }
}
