using LL.Core.Common;
using LL.Core.Runtimes;
using LL.Core.Updates;
using Xunit;

namespace LL.Tests.Runtimes;

/// <summary>
/// VIctory Bogdy: a zip published in numbered parts (<c>.zip.001</c> to <c>.004</c>, as the real v2.5.0 release) and
/// started by the package's own <c>scripts/PLAY_AMD.ps1</c>.
/// </summary>
public sealed class VictoryBogdyRuntimeTests
{
    private const string Zip = "victory-bogdy-v2.5.0-windows-x64-x86-64-v3.zip";
    private static readonly RuntimeManifest Victory = RuntimeTestData.LoadBundled(RuntimeIds.VictoryBogdy);

    /// <summary>The asset list of the real v2.5.0 release on git.victorybogdy.com (parts listed out of order on purpose).</summary>
    private static LarpReleaseInfo Release(string tag = "v2.5.0", params string[] skipParts)
    {
        List<ReleaseAssetInfo> assets =
        [
            new("LICENSE", 35823, "https://x.invalid/LICENSE"),
            new("NOTICE.md", 23102, "https://x.invalid/NOTICE.md"),
            new("SHA256SUMS.txt", 195, "https://x.invalid/SHA256SUMS.txt"),
            new("build-info.json", 229, "https://x.invalid/build-info.json"),
            new("victory-amd.exe", 30106624, "https://x.invalid/victory-amd.exe"),
            new($"{Zip}.003", 50331648, "https://x.invalid/3"),
            new($"{Zip}.001", 50331648, "https://x.invalid/1"),
            new($"{Zip}.004", 7953788, "https://x.invalid/4"),
            new($"{Zip}.002", 50331648, "https://x.invalid/2")
        ];
        assets.RemoveAll(a => skipParts.Any(p => a.Name.EndsWith(p, StringComparison.Ordinal)));
        return new LarpReleaseInfo(tag, $"VIctory Bogdy {tag}", DateTimeOffset.UtcNow, string.Empty, assets, RuntimeId: RuntimeIds.VictoryBogdy);
    }

    [Fact]
    public void BundledManifest_IsAnExperimentalWindowsRuntimeStartedByItsOwnScript()
    {
        Assert.True(Victory.IsExperimental);
        Assert.Equal(RuntimeSourceKind.Forgejo, Victory.Source.Kind);
        Assert.Equal(new Uri("https://git.victorybogdy.com"), Victory.Source.BaseUrl);
        Assert.Equal(["victory-amd.exe"], Victory.PackageLayout.ExecutableRelativePaths);

        RuntimeLaunchScript launch = Assert.IsType<RuntimeLaunchScript>(Victory.PackageLayout.Launch);
        Assert.Equal("scripts/PLAY_AMD.ps1", launch.ScriptRelativePath);
        Assert.Equal(RuntimeScriptShell.PowerShell7, launch.Shell);
        Assert.Contains(RuntimeLaunchScript.GameDirectoryToken, launch.Arguments);
        Assert.Contains(RuntimeLaunchScript.DataDirectoryToken, launch.Arguments);
    }

    [Theory]
    [InlineData("v2.5.0", true)]
    [InlineData("launcher-v2.0.0", false)]
    [InlineData("engine-catalog", false)]
    [InlineData("deps-v1", false)]
    public void Channel_TakesOnlyEngineReleases(string tag, bool expected)
    {
        LarpReleaseInfo release = Release(tag);

        Assert.Equal(expected, RuntimeReleaseMatcher.IsInChannel(Victory.Channels[0], release, includePrereleases: false));
    }

    [Fact]
    public void SelectAssets_JoinsTheNumberedPartsInOrderAndChecksTheJoinedZip()
    {
        Result<RuntimeAssetSelection> selected = RuntimeReleaseMatcher.SelectAssets(Victory.Channels[0], Release(), RuntimeInstallMode.Full);

        Assert.True(selected.IsSuccess, selected.Error?.Message);
        Assert.True(selected.Value.IsSplit);
        Assert.Equal(Zip, selected.Value.Package.Name);
        Assert.Equal((3 * 50331648L) + 7953788, selected.Value.Package.SizeBytes);
        Assert.Equal(["https://x.invalid/1", "https://x.invalid/2", "https://x.invalid/3", "https://x.invalid/4"], selected.Value.Parts.Select(static p => p.DownloadUrl));
        Assert.Equal("SHA256SUMS.txt", selected.Value.ChecksumAsset?.Name);
    }

    [Theory]
    [InlineData(".002")]
    [InlineData(".004")]
    public void SelectAssets_RefusesASplitPackageWithAMissingPart(string missing)
    {
        Result<RuntimeAssetSelection> selected = RuntimeReleaseMatcher.SelectAssets(Victory.Channels[0], Release("v2.5.0", missing), RuntimeInstallMode.Full);

        if (missing == ".004")
        {
            // A last part that is not published cannot be told apart from a package of three parts: the joined SHA-256 decides.
            Assert.True(selected.IsSuccess);
            Assert.Equal(3, selected.Value.Parts.Count);
            return;
        }

        Assert.True(selected.IsFailure);
        Assert.Equal("runtime.split_parts_invalid", selected.Error!.Code);
        Assert.Contains($"{Zip}.002", selected.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SelectAssets_ASingleFileKeepsItselfAsItsOnlyPart()
    {
        RuntimeManifest vodka = RuntimeTestData.LoadBundled(RuntimeIds.Vodka);
        LarpReleaseInfo release = new("v0.7.3", "v0.7.3", DateTimeOffset.UtcNow, string.Empty,
            [new ReleaseAssetInfo("vodka-win64.zip", 10, "https://x.invalid/vodka.zip")]);

        Result<RuntimeAssetSelection> selected = RuntimeReleaseMatcher.SelectAssets(vodka.Channels[0], release, RuntimeInstallMode.Full);

        Assert.True(selected.IsSuccess, selected.Error?.Message);
        Assert.False(selected.Value.IsSplit);
        Assert.Same(selected.Value.Package, Assert.Single(selected.Value.Parts));
    }

    [Theory]
    [InlineData("a.zip.001", "a.zip")]
    [InlineData("a.zip.002", null)]
    [InlineData("a.zip", null)]
    [InlineData(".001", null)]
    public void JoinedName_IsKnownOnlyForAFirstPart(string asset, string? expected) =>
        Assert.Equal(expected, SplitArchiveParts.JoinedName(asset));

    [Fact]
    public void ScriptLaunch_ReplacesEveryFolderTokenAndTrimsTrailingSeparators()
    {
        RuntimeLaunchScript launch = new(
            "scripts/PLAY_AMD.ps1",
            ["-GameDirectory", "{gameDir}", "-DataDirectory", "{dataDir}", "-CacheDirectory", "{cacheDir}", "-LogDirectory", "{logsDir}", "-Root", "{installDir}", "-NoConsole"]);
        RuntimeScriptFolders folders = new(@"D:\LL\runtimes\victory-bogdy\v2.5.0\", @"E:\Game\", @"D:\LL\data", @"D:\LL\cache\victory-bogdy", @"D:\LL\logs\");

        IReadOnlyList<string> args = RuntimeScriptLaunchPlanner.BuildArguments(launch, @"D:\LL\runtimes\victory-bogdy\v2.5.0\scripts\PLAY_AMD.ps1", folders);

        Assert.Equal(
            [
                "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", @"D:\LL\runtimes\victory-bogdy\v2.5.0\scripts\PLAY_AMD.ps1",
                "-GameDirectory", @"E:\Game", "-DataDirectory", @"D:\LL\data", "-CacheDirectory", @"D:\LL\cache\victory-bogdy",
                "-LogDirectory", @"D:\LL\logs", "-Root", @"D:\LL\runtimes\victory-bogdy\v2.5.0", "-NoConsole"
            ],
            args);
    }

    [Fact]
    public void ScriptLaunch_KeepsADriveRootWhole()
    {
        RuntimeLaunchScript launch = new("play.ps1", ["{gameDir}"]);

        IReadOnlyList<string> args = RuntimeScriptLaunchPlanner.BuildArguments(launch, @"C:\v\play.ps1", new RuntimeScriptFolders(@"C:\v", @"E:\", "d", "c", "l"));

        Assert.Equal(@"E:\", args[^1]);
    }

    [Theory]
    [InlineData("\"script\": \"scripts/PLAY_AMD.ps1\"", "\"script\": \"scripts/PLAY_AMD.ps1\"", true)]
    [InlineData("\"script\": \"scripts/PLAY_AMD.ps1\"", "\"script\": \"victory-amd.exe\"", false)]
    [InlineData("\"script\": \"scripts/PLAY_AMD.ps1\"", "\"script\": \"../PLAY_AMD.ps1\"", false)]
    [InlineData("\"shell\": \"pwsh\"", "\"shell\": \"powershell\"", true)]
    [InlineData("\"shell\": \"pwsh\"", "\"shell\": \"cmd\"", false)]
    [InlineData("\"-NoConsole\"", "\"-NoConsole; Remove-Item x\"", false)]
    [InlineData("\"{logsDir}\"", "\"{homeDir}\"", false)]
    public void Manifest_LaunchScript_IsAPackagedPowerShellScriptWithPlainArguments(string find, string replace, bool valid)
    {
        string json = File.ReadAllText(Path.Combine(RuntimeTestData.CatalogDirectory, "victory-bogdy.json"));
        Assert.Contains(find, json, StringComparison.Ordinal);

        Result<RuntimeManifest> parsed = RuntimeManifestParser.Parse(json.Replace(find, replace, StringComparison.Ordinal));

        Assert.Equal(valid, parsed.IsSuccess);
        if (replace == "\"shell\": \"powershell\"")
        {
            Assert.Equal(RuntimeScriptShell.WindowsPowerShell, parsed.Value.PackageLayout.Launch!.Shell);
        }
    }
}
