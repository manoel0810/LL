using LL.Core.Hardware;
using LL.Core.Runtimes;
using LL.Core.Updates;
using Xunit;

namespace LL.Tests.Runtimes;

/// <summary>Bundled catalog files and release shapes copied from the real larpcity/larp and larp-amd releases.</summary>
internal static class RuntimeTestData
{
    public static string RepoRoot { get; } =
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    public static string CatalogDirectory => Path.Combine(RepoRoot, "runtimes-catalog");

    public static RuntimeManifest LoadBundled(string id)
    {
        string json = File.ReadAllText(Path.Combine(CatalogDirectory, $"{id}.json"));
        var parsed = RuntimeManifestParser.Parse(json, isBuiltIn: true);
        Assert.True(parsed.IsSuccess, parsed.Error?.Message);
        return parsed.Value;
    }

    public static RuntimeCatalog BundledCatalog() =>
        RuntimeCatalog.Create([LoadBundled(RuntimeIds.LarpAmd), LoadBundled(RuntimeIds.LarpCity)]);

    public static HardwareProfile Hardware(HostOs os, GpuVendor vendor) => new(
        os, "CPU", 16, 32_768, 16_384, "GPU", vendor, GpuArchitecture.Unknown, 16_384, null, null, true);

    public static LarpReleaseInfo Release(string tag, bool prerelease, params string[] assets) => new(
        tag,
        tag,
        DateTimeOffset.UtcNow,
        string.Empty,
        [.. assets.Select(static a => new ReleaseAssetInfo(a, 100, $"https://example.invalid/{a}"))],
        prerelease,
        RuntimeIds.LarpCity);

    /// <summary>larpcity/larp v1.3.0: one stable release carrying the NVIDIA, AMD and Linux packages, no SHA256SUMS.txt.</summary>
    public static LarpReleaseInfo LarpCityStable130 => Release(
        "v1.3.0",
        false,
        "larp-v1.3.0-amd-windows-amd-FULL.zip",
        "larp-v1.3.0-amd-windows-amd-UPDATE.zip",
        "larp-v1.3.0-linux-linux-FULL.zip",
        "larp-v1.3.0-linux-linux-UPDATE.zip",
        "larp-v1.3.0-windows-FULL.zip",
        "larp-v1.3.0-windows-UPDATE.zip");

    public static LarpReleaseInfo LarpCityRc131 => Release(
        "v1.3.1-rc.1", true, "larp-v1.3.1-rc.1-windows-FULL.zip", "larp-v1.3.1-rc.1-windows-UPDATE.zip", "SHA256SUMS.txt");

    public static LarpReleaseInfo LarpCityAmdRc131 => Release(
        "v1.3.1-amd-rc.1", true, "larp-v1.3.1-amd-rc.1-windows-amd-FULL.zip", "larp-v1.3.1-amd-rc.1-windows-amd-UPDATE.zip", "SHA256SUMS.txt");

    public static LarpReleaseInfo LarpCityArcRc131 => Release(
        "v1.3.1-arc-rc.1", true, "larp-v1.3.1-arc-rc.1-windows-arc-FULL.zip", "larp-v1.3.1-arc-rc.1-windows-arc-UPDATE.zip", "SHA256SUMS.txt");

    public static LarpReleaseInfo LarpCityLinuxRc131 => Release(
        "v1.3.1-linux-rc.1", true, "larp-v1.3.1-linux-rc.1-linux-FULL.zip", "larp-v1.3.1-linux-rc.1-linux-UPDATE.zip", "SHA256SUMS.txt");
}
