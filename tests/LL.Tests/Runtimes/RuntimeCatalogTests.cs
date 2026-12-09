using LL.Core.Hardware;
using LL.Core.Runtimes;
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
}
