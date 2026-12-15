using LL.Core.Common;
using LL.Core.Hardware;
using LL.Core.Runtimes;
using LL.Core.Updates;
using Xunit;

namespace LL.Tests.Runtimes;

public sealed class RuntimeCatalogTests
{
    private static RuntimeManifest Fork(string id, string name, int priority = 10, string? buildRegex = null, params string[] markers) =>
        RuntimeTestData.LoadBundled(RuntimeIds.LarpAmd) with
        {
            Id = id,
            DisplayName = name,
            AdapterFamily = RuntimeAdapterFamily.GenericLarp,
            DetectionSignatures = new RuntimeDetectionSignatures(priority, markers, buildRegex)
        };

    [Fact]
    public void Create_UserFileOverridesBundledByIdAndAppendsForksByName()
    {
        RuntimeManifest amd = RuntimeTestData.LoadBundled(RuntimeIds.LarpAmd);
        RuntimeManifest city = RuntimeTestData.LoadBundled(RuntimeIds.LarpCity);
        RuntimeManifest cityOverride = city with { DisplayName = "LarpCity (custom)" };

        RuntimeCatalog catalog = RuntimeCatalog.Create(
            [amd, city],
            [Fork("zeta", "Zeta"), cityOverride, Fork("darner", "Darner")]);

        Assert.Equal(["larp-amd", "larpcity", "darner", "zeta"], catalog.Runtimes.Select(static r => r.Id));
        Assert.Equal("LarpCity (custom)", catalog.Find("LARPCITY")!.DisplayName);
        Assert.False(catalog.Find("larpcity")!.IsBuiltIn);
        Assert.True(catalog.Find("larp-amd")!.IsBuiltIn);
        Assert.Equal("larp-amd", catalog.DefaultRuntime!.Id);
        Assert.Null(catalog.Find("missing"));
        Assert.Null(RuntimeCatalog.Create([]).DefaultRuntime);
    }

    [Theory]
    [InlineData(HostOs.Windows, GpuVendor.Nvidia, "windows-nvidia")]
    [InlineData(HostOs.Windows, GpuVendor.Amd, "windows-amd")]
    [InlineData(HostOs.Windows, GpuVendor.Intel, "windows-arc")]
    [InlineData(HostOs.Linux, GpuVendor.Amd, "linux-proton")]
    [InlineData(HostOs.Linux, GpuVendor.Nvidia, "linux-proton")]
    [InlineData(HostOs.MacOs, GpuVendor.Apple, null)]
    public void RecommendChannel_LarpCity_MatchesOsAndGpu(HostOs os, GpuVendor vendor, string? expected)
    {
        RuntimeManifest city = RuntimeTestData.LoadBundled(RuntimeIds.LarpCity);
        Assert.Equal(expected, RuntimeCatalog.RecommendChannel(city, RuntimeTestData.Hardware(os, vendor))?.Id);
    }

    [Fact]
    public void RecommendChannel_PrefersVendorSpecificChannelAndToleratesUnknownHardware()
    {
        RuntimeManifest city = RuntimeTestData.LoadBundled(RuntimeIds.LarpCity);
        RuntimeChannelSpec generic = city.Channels[0] with { Id = "windows-any", GpuVendors = [GpuVendor.Amd, GpuVendor.Nvidia, GpuVendor.Intel] };
        RuntimeManifest withGeneric = city with { Channels = [generic, .. city.Channels] };

        Assert.Equal("windows-amd", RuntimeCatalog.RecommendChannel(withGeneric, RuntimeTestData.Hardware(HostOs.Windows, GpuVendor.Amd))!.Id);
        Assert.Equal("windows-any", RuntimeCatalog.RecommendChannel(withGeneric, null)!.Id);
        Assert.Equal(5, RuntimeCatalog.CompatibleChannels(withGeneric, RuntimeTestData.Hardware(HostOs.Unknown, GpuVendor.Unknown)).Count);
        Assert.Equal("windows-amd", RuntimeCatalog.RecommendChannel(
            RuntimeTestData.LoadBundled(RuntimeIds.LarpAmd), RuntimeTestData.Hardware(HostOs.Linux, GpuVendor.Nvidia))!.Id);
    }

    [Fact]
    public void Detect_DeclaredRuntimeWinsAndKeepsKnownChannel()
    {
        RuntimeCatalog catalog = RuntimeTestData.BundledCatalog();
        LocalPackageSnapshot snapshot = new("Larp", ["bin/larp.exe", "launcher.ini"], "larp-amd", RuntimeIds.LarpCity, "windows-amd");

        RuntimeDetection detection = catalog.Detect(snapshot)!;

        Assert.Equal(RuntimeIds.LarpCity, detection.Runtime.Id);
        Assert.Equal("windows-amd", detection.ChannelId);
        Assert.Equal(RuntimeDetectionConfidence.Declared, detection.Confidence);
    }

    [Fact]
    public void Detect_BuildTextThenMarkersByPriorityThenFallback()
    {
        RuntimeCatalog catalog = RuntimeTestData.BundledCatalog();

        RuntimeDetection byBuild = catalog.Detect(new LocalPackageSnapshot("larp-amd-fix-4.2", ["bin/larp.exe"], "larp.exe tag amd-4.6"))!;
        Assert.Equal(RuntimeIds.LarpAmd, byBuild.Runtime.Id);
        Assert.Equal(RuntimeDetectionConfidence.BuildText, byBuild.Confidence);
        Assert.Equal("windows-amd", byBuild.ChannelId);
        Assert.Equal("larp-amd-fix-4.2", byBuild.Tag);

        // Both runtimes' markers present: LarpCity has the higher priority.
        RuntimeDetection byMarker = catalog.Detect(new LocalPackageSnapshot(
            "larp-v1.3.0-amd-windows-amd-FULL",
            ["bin\\larp.exe", "launcher.ini", "bin\\streamline\\"]))!;
        Assert.Equal(RuntimeIds.LarpCity, byMarker.Runtime.Id);
        Assert.Equal(RuntimeDetectionConfidence.MarkerFiles, byMarker.Confidence);
        Assert.Equal("windows-amd", byMarker.ChannelId);
        Assert.Equal("v1.3.0-amd", byMarker.Tag);

        RuntimeDetection unknown = catalog.Detect(new LocalPackageSnapshot("Larp", ["bin/larp.exe"]))!;
        Assert.Equal(RuntimeIds.LarpAmd, unknown.Runtime.Id);
        Assert.Equal(RuntimeDetectionConfidence.Fallback, unknown.Confidence);
    }

    [Fact]
    public void Detect_MultiChannelRuntimeWithoutRecognisableFolderLeavesChannelOpen()
    {
        RuntimeDetection detection = RuntimeTestData.BundledCatalog()
            .Detect(new LocalPackageSnapshot("Larp", ["FRAME-GENERATION.md"]))!;

        Assert.Equal(RuntimeIds.LarpCity, detection.Runtime.Id);
        Assert.Null(detection.ChannelId);
        Assert.Null(detection.Tag);
    }

    [Fact]
    public void Detect_UserForkOutranksBundledWhenItsPriorityIsHigher()
    {
        RuntimeCatalog catalog = RuntimeCatalog.Create(
            [RuntimeTestData.LoadBundled(RuntimeIds.LarpAmd), RuntimeTestData.LoadBundled(RuntimeIds.LarpCity)],
            [Fork("vida-larp", "VIda-LARP", 200, "VIda", "vida.txt")]);

        Assert.Equal("vida-larp", catalog.Detect(new LocalPackageSnapshot("x", ["launcher.ini"], "VIda build 3 / larp-amd"))!.Runtime.Id);
        Assert.Equal("vida-larp", catalog.Detect(new LocalPackageSnapshot("x", ["VIDA.TXT", "FRAME-GENERATION.md"]))!.Runtime.Id);
    }

    [Fact]
    public void Create_LaterDuplicatesReplaceEarlierOnes()
    {
        RuntimeManifest amd = RuntimeTestData.LoadBundled(RuntimeIds.LarpAmd);
        RuntimeCatalog catalog = RuntimeCatalog.Create(
            [amd, amd with { DisplayName = "second" }],
            [Fork("fork", "first fork"), Fork("FORK", "second fork")]);

        Assert.Equal(2, catalog.Runtimes.Count);
        Assert.Equal("second", catalog.Find(RuntimeIds.LarpAmd)!.DisplayName);
        Assert.Equal("second fork", catalog.Find("fork")!.DisplayName);
        Assert.Null(catalog.Find(null));
        Assert.Null(amd.FindChannel(null));
    }

    [Theory]
    [InlineData(HostOs.Windows, GpuVendor.Nvidia, "larpcity:windows-nvidia", "larpcity")]
    [InlineData(HostOs.Windows, GpuVendor.Amd, "larpcity:windows-amd,larp-amd:windows-amd", "larpcity,larp-amd")]
    [InlineData(HostOs.Windows, GpuVendor.Intel, "larpcity:windows-arc", "larpcity")]
    [InlineData(HostOs.Linux, GpuVendor.Amd, "larpcity:linux-proton", "larpcity")]
    [InlineData(HostOs.Linux, GpuVendor.Nvidia, "larpcity:linux-proton", "larpcity")]
    public void RecommendRuntimes_FollowsThePlansHardwareRules(HostOs os, GpuVendor vendor, string expectedFirst, string highlighted)
    {
        IReadOnlyList<RuntimeRecommendation> recommendations = RuntimeTestData.BundledCatalog().RecommendRuntimes(RuntimeTestData.Hardware(os, vendor));

        string[] expected = expectedFirst.Split(',');
        Assert.Equal(expected, recommendations.Take(expected.Length).Select(static r => $"{r.Runtime.Id}:{r.Channel.Id}"));
        Assert.Equal(highlighted.Split(','), recommendations.Where(static r => r.IsHighlighted).Select(static r => r.Runtime.Id));
    }

    [Fact]
    public void RecommendRuntimes_WithoutHardwareHighlightsOnlyTheDefaultRuntime()
    {
        IReadOnlyList<RuntimeRecommendation> recommendations = RuntimeTestData.BundledCatalog().RecommendRuntimes(null);

        Assert.Equal(2, recommendations.Count);
        RuntimeRecommendation first = recommendations[0];
        Assert.Equal(RuntimeIds.LarpAmd, first.Runtime.Id);
        Assert.True(first.IsHighlighted);
        Assert.False(recommendations[1].IsHighlighted);
    }

    [Fact]
    public void RecommendRuntimes_LeavesOutRuntimesWithNoChannelForTheMachine()
    {
        RuntimeCatalog catalog = RuntimeCatalog.Create([RuntimeTestData.LoadBundled(RuntimeIds.LarpAmd)]);

        Assert.Empty(catalog.RecommendRuntimes(RuntimeTestData.Hardware(HostOs.MacOs, GpuVendor.Apple)));
    }

    private static RuntimeCatalog CatalogWithNeo() =>
        RuntimeCatalog.Create([
            RuntimeTestData.LoadBundled(RuntimeIds.LarpAmd),
            RuntimeTestData.LoadBundled(RuntimeIds.LarpCityNeo),
            RuntimeTestData.LoadBundled(RuntimeIds.LarpCity)]);

    [Fact]
    public void LarpCityNeo_IsExperimentalAndListedLast()
    {
        RuntimeCatalog catalog = CatalogWithNeo();
        RuntimeManifest neo = catalog.Find(RuntimeIds.LarpCityNeo)!;

        Assert.True(neo.IsExperimental);
        Assert.False(catalog.Find(RuntimeIds.LarpCity)!.IsExperimental);
        Assert.Equal([RuntimeIds.LarpAmd, RuntimeIds.LarpCity, RuntimeIds.LarpCityNeo], catalog.Runtimes.Select(static r => r.Id));
        Assert.Equal(RuntimeIds.LarpAmd, catalog.DefaultRuntime?.Id);
        Assert.Equal(RuntimeSourceKind.Forgejo, neo.Source.Kind);
        Assert.Equal("larpcity-neo", neo.Source.Repository);
        Assert.False(neo.Capabilities.SupportsIncrementalUpdate);
        Assert.False(neo.Capabilities.SupportsLangFlag);
    }

    [Fact]
    public void Vodka_IsAnExperimentalNvidiaRuntimeThatFinishesItsOwnInstall()
    {
        RuntimeManifest vodka = RuntimeTestData.LoadBundled(RuntimeIds.Vodka);

        Assert.False(vodka.IsExperimental);
        Assert.Equal(("skuza-oss", "vodka"), (vodka.Source.Owner, vodka.Source.Repository));
        RuntimeChannelSpec channel = Assert.Single(vodka.Channels);
        Assert.Equal([GpuVendor.Nvidia, GpuVendor.Amd], channel.GpuVendors);
        Assert.Equal(["vodka.exe"], vodka.PackageLayout.ExecutableRelativePaths);
        Assert.Equal("scripts/get-runtimes.ps1", vodka.PackageLayout.Setup?.ScriptRelativePath);
        Assert.Contains("D3D12/D3D12Core.dll", vodka.PackageLayout.Setup!.CompletedWhenFilesExist);
        Assert.True(vodka.Capabilities.MfgUnlockerTakesDllPath);
        Assert.True(vodka.Capabilities.SupportsCardBudgetFlag);
        Assert.False(vodka.Capabilities.SupportsLangFlag);

        // Asset names of the real v0.5.5 release.
        LarpReleaseInfo release = RuntimeTestData.Release("v0.5.5", false, "vodka-win64.zip", "SHA256SUMS.txt");
        Result<RuntimeAssetSelection> selection = RuntimeReleaseMatcher.SelectAssets(channel, release, RuntimeInstallMode.Full);
        Assert.True(selection.IsSuccess, selection.Error?.Message);
        Assert.Equal("vodka-win64.zip", selection.Value.Package.Name);
    }

    [Fact]
    public void Vodka_IsNeverOfferedForAnIntelCard()
    {
        RuntimeCatalog catalog = RuntimeCatalog.Create([RuntimeTestData.LoadBundled(RuntimeIds.LarpAmd), RuntimeTestData.LoadBundled(RuntimeIds.Vodka)]);

        IReadOnlyList<RuntimeRecommendation> recommendations = catalog.RecommendRuntimes(RuntimeTestData.Hardware(HostOs.Windows, GpuVendor.Intel));

        Assert.DoesNotContain(recommendations, static r => r.Runtime.Id == RuntimeIds.Vodka);
    }

    [Theory]
    [InlineData(true, true, "mfg")]
    [InlineData(true, false, null)]
    [InlineData(false, true, null)]
    public void ApplyMfgUnlockerPath_PassesTheDllInsteadOfASwitch(bool wanted, bool installed, string? expectedFolder)
    {
        string program = Path.Combine(Path.GetTempPath(), "vodka");
        string dll = Path.Combine(program, "mfg", "MFGUnlocker.dll");
        Dictionary<string, string> env = new() { ["LARP_MFG_UNLOCKER"] = wanted ? "1" : "0", ["LARP_DLSS_PATH"] = "x" };

        RuntimeLaunchPlanner.ApplyMfgUnlockerPath(new RuntimeCapabilities { MfgUnlockerTakesDllPath = true }, env, program, p => installed && p == dll);

        Assert.Equal(expectedFolder is null ? null : dll, env.GetValueOrDefault("LARP_MFG_UNLOCKER"));
        Assert.Equal("x", env["LARP_DLSS_PATH"]);
    }

    [Fact]
    public void ApplyMfgUnlockerPath_PrefersTheUsersDllAndLeavesOtherRuntimesAlone()
    {
        Dictionary<string, string> vodka = new() { ["LARP_MFG_UNLOCKER"] = "1", ["LARP_MFG_UNLOCKER_DLL"] = @"D:\own\MFGUnlocker.dll" };
        Dictionary<string, string> city = new(vodka);

        RuntimeLaunchPlanner.ApplyMfgUnlockerPath(new RuntimeCapabilities { MfgUnlockerTakesDllPath = true }, vodka, "C:\\vodka", static _ => true);
        RuntimeLaunchPlanner.ApplyMfgUnlockerPath(RuntimeCapabilities.None, city, "C:\\city", static _ => true);

        Assert.Equal(@"D:\own\MFGUnlocker.dll", vodka["LARP_MFG_UNLOCKER"]);
        Assert.False(vodka.ContainsKey("LARP_MFG_UNLOCKER_DLL"));
        Assert.Equal("1", city["LARP_MFG_UNLOCKER"]);
    }

    [Theory]
    [InlineData(GpuVendor.Nvidia, "windows-nvidia")]
    [InlineData(GpuVendor.Amd, "windows-amd")]
    public void RecommendRuntimes_ListsNeoLastAndNeverHighlightsIt(GpuVendor vendor, string neoChannel)
    {
        IReadOnlyList<RuntimeRecommendation> recommendations = CatalogWithNeo().RecommendRuntimes(RuntimeTestData.Hardware(HostOs.Windows, vendor));

        RuntimeRecommendation last = recommendations[^1];
        Assert.Equal(RuntimeIds.LarpCityNeo, last.Runtime.Id);
        Assert.Equal(neoChannel, last.Channel.Id);
        Assert.False(last.IsHighlighted);
        Assert.Contains(recommendations, static r => r.IsHighlighted && r.Runtime.Id == RuntimeIds.LarpCity);
    }

    [Fact]
    public void RecommendRuntimes_LeavesNeoOutWhereItHasNoBuild()
    {
        Assert.DoesNotContain(
            CatalogWithNeo().RecommendRuntimes(RuntimeTestData.Hardware(HostOs.Linux, GpuVendor.Nvidia)),
            static r => r.Runtime.Id == RuntimeIds.LarpCityNeo);
    }

    /// <summary>Asset names of neo-t6 on git.larpcity.xyz (2026-12-10): FULL only, one checksum file per build.</summary>
    [Theory]
    [InlineData("windows-nvidia", "larpcity-neo-t6-windows-nvidia-FULL.zip", "sha256.txt")]
    [InlineData("windows-amd", "larpcity-neo-t6-windows-amd-FULL.zip", "sha256-amd.txt")]
    public void LarpCityNeo_ChannelsPickTheirFullZipAndChecksumFile(string channelId, string expectedZip, string expectedChecksum)
    {
        RuntimeManifest neo = RuntimeTestData.LoadBundled(RuntimeIds.LarpCityNeo);
        LarpReleaseInfo t6 = new(
            "neo-t6", "LarpCity Neo - Test 6", DateTimeOffset.UtcNow, "**Shader cache impact: FULL (both packages).**",
            [
                new ReleaseAssetInfo("larpcity-neo-t6-windows-amd-FULL.zip", 1, "https://git.larpcity.xyz/a"),
                new ReleaseAssetInfo("larpcity-neo-t6-windows-nvidia-FULL.zip", 1, "https://git.larpcity.xyz/n"),
                new ReleaseAssetInfo("sha256-amd.txt", 1, "https://git.larpcity.xyz/sa"),
                new ReleaseAssetInfo("sha256.txt", 1, "https://git.larpcity.xyz/sn")
            ],
            RuntimeId: RuntimeIds.LarpCityNeo);
        RuntimeChannelSpec channel = neo.FindChannel(channelId)!;

        Assert.True(RuntimeReleaseMatcher.IsInChannel(channel, t6, includePrereleases: false));
        RuntimeAssetSelection selection = RuntimeReleaseMatcher.SelectAssets(channel, t6, RuntimeInstallMode.Full).Value;
        Assert.Equal(expectedZip, selection.Package.Name);
        Assert.Equal(expectedChecksum, RuntimeReleaseMatcher.FindChecksumAsset(channel, t6, selection.Package)?.Name);
        Assert.True(RuntimeReleaseMatcher.SelectAssets(channel, t6, RuntimeInstallMode.IncrementalUpdate).IsFailure);
        Assert.Equal(ShaderCacheImpact.Full, RuntimeChangelogAnalyzer.Analyze(neo.ChangelogRules, t6.BodyMarkdown).CacheImpact);
    }

    [Theory]
    [InlineData("Build: neo-t6 (d9456f1)", new string[0])]
    [InlineData(null, new[] { "README-NEO.txt", "bin/larp.exe" })]
    [InlineData(null, new[] { "copy-from-larp.cmd", "bin/streamline/sl.interposer.dll", "FRAME-GENERATION.md" })]
    public void Detect_ANeoFolderIsNotTakenForLarpCity(string? buildText, string[] paths)
    {
        RuntimeDetection? detection = CatalogWithNeo().Detect(new LocalPackageSnapshot("LarpNeo-neo-t6", paths, buildText));

        Assert.Equal(RuntimeIds.LarpCityNeo, detection?.Runtime.Id);
        Assert.Equal("neo-t6", detection?.Tag);
    }

    [Fact]
    public void Detect_ARegularLarpCityFolderStaysLarpCity()
    {
        RuntimeDetection? detection = CatalogWithNeo().Detect(
            new LocalPackageSnapshot("Larp", ["FRAME-GENERATION.md", "bin/larp.exe"], "LarpCity v1.3.0"));

        Assert.Equal(RuntimeIds.LarpCity, detection?.Runtime.Id);
    }

    [Theory]
    [InlineData("MiniXS.exe", true)]
    [InlineData("scripts/get.ps1", true)]
    [InlineData("tools/other.exe", false)]
    [InlineData("cmd.exe", false)]
    public void Manifest_SetupStep_IsAScriptOrTheRuntimesOwnProgram(string script, bool valid)
    {
        string json = File.ReadAllText(Path.Combine(RuntimeTestData.CatalogDirectory, "minixs.json"))
            .Replace("\"script\": \"MiniXS.exe\"", $"\"script\": \"{script}\"", StringComparison.Ordinal);

        Result<RuntimeManifest> parsed = RuntimeManifestParser.Parse(json);

        Assert.Equal(valid, parsed.IsSuccess);
        if (valid)
        {
            Assert.Equal(script.EndsWith(".exe", StringComparison.Ordinal), parsed.Value.PackageLayout.Setup!.RunsProgram);
        }
    }
}
