using LL.Core.Common;
using LL.Core.Runtimes;
using LL.Core.Updates;
using Xunit;

namespace LL.Tests.Runtimes;

public sealed class RuntimeReleaseMatcherTests
{
    private static readonly RuntimeManifest City = RuntimeTestData.LoadBundled(RuntimeIds.LarpCity);
    private static readonly LarpReleaseInfo[] CityReleases =
    [
        RuntimeTestData.LarpCityStable130,
        RuntimeTestData.LarpCityRc131,
        RuntimeTestData.LarpCityAmdRc131,
        RuntimeTestData.LarpCityArcRc131,
        RuntimeTestData.LarpCityLinuxRc131
    ];

    [Theory]
    [InlineData("windows-nvidia", false, "v1.3.0")]
    [InlineData("windows-nvidia", true, "v1.3.0,v1.3.1-rc.1")]
    [InlineData("windows-amd", true, "v1.3.0,v1.3.1-amd-rc.1")]
    [InlineData("windows-arc", false, "")]
    [InlineData("windows-arc", true, "v1.3.1-arc-rc.1")]
    [InlineData("linux-proton", true, "v1.3.0,v1.3.1-linux-rc.1")]
    public void IsInChannel_SplitsSharedAndChannelTags(string channelId, bool includePrereleases, string expectedTags)
    {
        RuntimeChannelSpec channel = City.FindChannel(channelId)!;

        string[] tags = [.. CityReleases.Where(r => RuntimeReleaseMatcher.IsInChannel(channel, r, includePrereleases)).Select(static r => r.TagName)];

        Assert.Equal(expectedTags.Length == 0 ? [] : expectedTags.Split(','), tags);
    }

    [Theory]
    [InlineData("windows-nvidia", RuntimeInstallMode.Full, "larp-v1.3.0-windows-FULL.zip")]
    [InlineData("windows-nvidia", RuntimeInstallMode.IncrementalUpdate, "larp-v1.3.0-windows-UPDATE.zip")]
    [InlineData("windows-amd", RuntimeInstallMode.Full, "larp-v1.3.0-amd-windows-amd-FULL.zip")]
    [InlineData("linux-proton", RuntimeInstallMode.IncrementalUpdate, "larp-v1.3.0-linux-linux-UPDATE.zip")]
    public void SelectAssets_StableReleasePicksTheChannelsOwnPackage(string channelId, RuntimeInstallMode mode, string expected)
    {
        Result<RuntimeAssetSelection> selected = new LarpCityRuntimeAdapter()
            .SelectAssets(City, City.FindChannel(channelId)!, RuntimeTestData.LarpCityStable130, mode);

        Assert.True(selected.IsSuccess, selected.Error?.Message);
        Assert.Equal(expected, selected.Value.Package.Name);
        Assert.Equal(mode, selected.Value.Mode);
        Assert.Null(selected.Value.ChecksumAsset); // v1.3.0 ships its checksums only in the release notes
    }

    [Fact]
    public void SelectAssets_ReleaseCandidateCarriesSha256Sums()
    {
        Result<RuntimeAssetSelection> selected = RuntimeReleaseMatcher.SelectAssets(
            City.FindChannel("windows-amd")!, RuntimeTestData.LarpCityAmdRc131, RuntimeInstallMode.Full);

        Assert.Equal("larp-v1.3.1-amd-rc.1-windows-amd-FULL.zip", selected.Value.Package.Name);
        Assert.Equal("SHA256SUMS.txt", selected.Value.ChecksumAsset?.Name);
    }

    [Fact]
    public void SelectAssets_MissingAmbiguousAndUnsupportedUpdatesFail()
    {
        RuntimeChannelSpec arc = City.FindChannel("windows-arc")!;
        Assert.Equal("runtime.asset_not_found", RuntimeReleaseMatcher.SelectAssets(arc, RuntimeTestData.LarpCityStable130, RuntimeInstallMode.Full).Error!.Code);

        RuntimeChannelSpec greedy = arc with { FullAssetPattern = "-FULL\\.zip$" };
        Assert.Equal("runtime.asset_ambiguous", RuntimeReleaseMatcher.SelectAssets(greedy, RuntimeTestData.LarpCityStable130, RuntimeInstallMode.Full).Error!.Code);

        RuntimeManifest amd = RuntimeTestData.LoadBundled(RuntimeIds.LarpAmd);
        LarpReleaseInfo amdRelease = RuntimeTestData.Release("amd-4.6.1", false, "larp-amd-4.6.1.zip");
        Assert.Equal("runtime.update_not_offered", new LarpAmdRuntimeAdapter()
            .SelectAssets(amd, amd.Channels[0], amdRelease, RuntimeInstallMode.IncrementalUpdate).Error!.Code);

        RuntimeManifest cityWithoutUpdates = City with { Capabilities = RuntimeCapabilities.None };
        Assert.Equal("runtime.update_not_offered", new LarpCityRuntimeAdapter()
            .SelectAssets(cityWithoutUpdates, City.Channels[0], RuntimeTestData.LarpCityStable130, RuntimeInstallMode.IncrementalUpdate).Error!.Code);
    }

    [Fact]
    public void LarpAmdAdapter_PicksCurrentZipIgnoresLooseExeAndFallsBackToTheOnlyZip()
    {
        RuntimeManifest amd = RuntimeTestData.LoadBundled(RuntimeIds.LarpAmd);
        LarpAmdRuntimeAdapter adapter = new();

        LarpReleaseInfo current = RuntimeTestData.Release("v2026.12.06-amd-4.5.1", false, "larp-amd-fix-4.5.1.zip", "larp.exe");
        Assert.Equal("larp-amd-fix-4.5.1.zip", adapter.SelectAssets(amd, amd.Channels[0], current, RuntimeInstallMode.Full).Value.Package.Name);

        LarpReleaseInfo renamed = RuntimeTestData.Release("old", false, "build-2026.zip", "larp.exe");
        Assert.Equal("build-2026.zip", adapter.SelectAssets(amd, amd.Channels[0], renamed, RuntimeInstallMode.Full).Value.Package.Name);

        LarpReleaseInfo twoZips = RuntimeTestData.Release("odd", false, "a.zip", "b.zip");
        Assert.True(adapter.SelectAssets(amd, amd.Channels[0], twoZips, RuntimeInstallMode.Full).IsFailure);
    }

    [Fact]
    public void FilterForChannel_ReturnsNewestFirstAndChecksumFallsBackToSiblingSha256()
    {
        RuntimeChannelSpec nvidia = City.FindChannel("windows-nvidia")!;
        LarpReleaseInfo older = RuntimeTestData.LarpCityStable130 with { PublishedAt = DateTimeOffset.UtcNow.AddDays(-9) };
        IReadOnlyList<LarpReleaseInfo> filtered = RuntimeReleaseMatcher.FilterForChannel(nvidia, [older, RuntimeTestData.LarpCityRc131], true);
        Assert.Equal(["v1.3.1-rc.1", "v1.3.0"], filtered.Select(static r => r.TagName));

        LarpReleaseInfo withSibling = RuntimeTestData.Release("v2.0.0", false, "larp-v2.0.0-windows-FULL.zip", "larp-v2.0.0-windows-FULL.zip.sha256");
        Assert.Equal("larp-v2.0.0-windows-FULL.zip.sha256",
            RuntimeReleaseMatcher.SelectAssets(nvidia, withSibling, RuntimeInstallMode.Full).Value.ChecksumAsset?.Name);
    }

    [Fact]
    public void Registry_ResolvesByFamilyWithGenericFallback()
    {
        RuntimeAdapterRegistry registry = RuntimeAdapterRegistry.CreateDefault();

        Assert.IsType<LarpAmdRuntimeAdapter>(registry.Resolve(RuntimeTestData.LoadBundled(RuntimeIds.LarpAmd)));
        Assert.IsType<LarpCityRuntimeAdapter>(registry.Resolve(City));
        Assert.IsType<GenericLarpRuntimeAdapter>(registry.Resolve(City with { AdapterFamily = RuntimeAdapterFamily.GenericLarp }));
        Assert.IsType<GenericLarpRuntimeAdapter>(new RuntimeAdapterRegistry([]).Resolve(City));
    }

    [Fact]
    public void Adapters_AnalyzeWithTheirManifestRulesAndGenericRefusesUpdatesWithoutCapability()
    {
        RuntimeAdapterRegistry registry = RuntimeAdapterRegistry.CreateDefault();
        RuntimeManifest amd = RuntimeTestData.LoadBundled(RuntimeIds.LarpAmd);
        RuntimeManifest fork = City with { Id = "fork", AdapterFamily = RuntimeAdapterFamily.GenericLarp, Capabilities = RuntimeCapabilities.None };

        Assert.Equal(ShaderCacheImpact.Full, registry.Resolve(amd).AnalyzeChangelog(amd, "**Shader recompile: yes**").CacheImpact);
        Assert.Equal(ShaderCacheImpact.None, registry.Resolve(City).AnalyzeChangelog(City, "> **Shader cache impact: NONE.**").CacheImpact);
        Assert.Equal(ShaderCacheImpact.Partial, registry.Resolve(fork).AnalyzeChangelog(fork, "Shader cache impact: PARTIAL").CacheImpact);

        IRuntimeAdapter generic = registry.Resolve(fork);
        Assert.Equal("runtime.update_not_offered", generic
            .SelectAssets(fork, fork.Channels[0], RuntimeTestData.LarpCityStable130, RuntimeInstallMode.IncrementalUpdate).Error!.Code);
        Assert.Equal("larp-v1.3.0-windows-FULL.zip", generic
            .SelectAssets(fork, fork.Channels[0], RuntimeTestData.LarpCityStable130, RuntimeInstallMode.Full).Value.Package.Name);
    }
}
