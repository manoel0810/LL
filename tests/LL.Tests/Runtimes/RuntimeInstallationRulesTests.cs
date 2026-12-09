using LL.Core.Common;
using LL.Core.Runtimes;
using Xunit;

namespace LL.Tests.Runtimes;

public sealed class RuntimeInstallationRulesTests
{
    /// <summary>The "Checksums (SHA-256)" block of the larpcity/larp v1.3.0 release notes, verbatim layout.</summary>
    private const string LarpCity130ChecksumBlock = """
        ### Checksums (SHA-256)
        ```
        larp-v1.3.0-windows-FULL.zip                 4B8E5AA91FEB90FF199679624EFEF402DC9864D11773533FC7D075D734873BE7
        larp-v1.3.0-amd-windows-amd-FULL.zip         E767D83F171E1FBBE5526382F6FC766B973D24FCB01E4C45D59FA1BDEA256F73
        bin\larp.exe (NVIDIA)                        486050EC3B81A4688138F298DB549116249FFE67E558EEB55B51638903C4115C
        ```

        Built from `release/v1.3.0` @ `f2d29fea48a920b608c2e750d25ebfe06e0288c2` (NVIDIA).
        """;

    [Fact]
    public void Checksums_ReadReleaseNotesTableWithNameFirstAndUpperCaseHash()
    {
        IReadOnlyDictionary<string, string> digests = ReleaseChecksums.Parse(LarpCity130ChecksumBlock);

        Assert.Equal("4b8e5aa91feb90ff199679624efef402dc9864d11773533fc7d075d734873be7", digests["larp-v1.3.0-windows-FULL.zip"]);
        Assert.Equal("e767d83f171e1fbbe5526382f6fc766b973d24fcb01e4c45d59fa1bdea256f73", digests["LARP-V1.3.0-AMD-WINDOWS-AMD-FULL.ZIP"]);
        Assert.Equal(3, digests.Count); // the 40-hex commit id is not a SHA-256
    }

    [Theory]
    [InlineData("{0}  larp-amd-4.6.zip")]
    [InlineData("{0} *larp-amd-4.6.zip")]
    [InlineData("| `larp-amd-4.6.zip` | `{0}` |")]
    [InlineData("larp-amd-4.6.zip\t{0}\r")]
    public void Checksums_ReadSumsFilesAndMarkdownRows(string lineFormat)
    {
        string hash = new('c', 64);
        Assert.Equal(hash, ReleaseChecksums.Parse(string.Format(System.Globalization.CultureInfo.InvariantCulture, lineFormat, hash))["larp-amd-4.6.zip"]);
    }

    [Fact]
    public void Checksums_IgnoreLinesWithTwoDigestsAndNormalizeGitHubDigests()
    {
        string a = new('a', 64);
        Assert.Empty(ReleaseChecksums.Parse($"{a} {a} x.zip"));
        Assert.Empty(ReleaseChecksums.Parse(null));

        Assert.Equal(a, ReleaseChecksums.Normalize($"sha256:{a.ToUpperInvariant()}"));
        Assert.Equal(a, ReleaseChecksums.Normalize($"  {a} "));
        Assert.Null(ReleaseChecksums.Normalize($"sha512:{a}"));
        Assert.Null(ReleaseChecksums.Normalize(new string('g', 64)));
        Assert.Null(ReleaseChecksums.Normalize(""));
    }

    [Fact]
    public void InstallationIds_AddChannelOnlyForMultiChannelRuntimesAndSanitiseTags()
    {
        RuntimeManifest city = RuntimeTestData.LoadBundled(RuntimeIds.LarpCity);
        RuntimeManifest amd = RuntimeTestData.LoadBundled(RuntimeIds.LarpAmd);

        Assert.Equal("larpcity/windows-amd/v1.3.0", ManagedInstallationIds.Create(city, city.FindChannel("windows-amd")!, "v1.3.0"));
        Assert.Equal("larp-amd/amd-4.6.1", ManagedInstallationIds.Create(amd, amd.Channels[0], "amd-4.6.1"));
        Assert.Equal("larp-amd/a_b_.._c", ManagedInstallationIds.Create(amd, amd.Channels[0], "a/b\\..\\c"));
        Assert.Equal("_", ManagedInstallationIds.ToSegment(".."));
    }

    [Theory]
    [InlineData("larpcity/windows-amd/v1.3.0", true)]
    [InlineData("larp-amd/amd-4.6.1", true)]
    [InlineData("amd-4.6.1", false)]          // legacy id: runtimes/larp/<tag>
    [InlineData("larp/amd-4.6.1", false)]     // must not alias the legacy folder
    [InlineData("larpcity/../../evil", false)]
    [InlineData("larpcity//v1", false)]
    [InlineData("a/b/c/d", false)]
    [InlineData("larpcity/v1 (copy)", false)]
    [InlineData("", false)]
    public void InstallationIds_OnlyAcceptSafeNewLayoutIds(string id, bool valid)
    {
        Assert.Equal(valid, ManagedInstallationIds.TryGetSegments(id, out IReadOnlyList<string> segments));
        Assert.Equal(valid, segments.Count > 0);
    }

    [Theory]
    [InlineData("data/save.dat", true)]
    [InlineData("data", true)]
    [InlineData(@"cache\shaders\a.bin", true)]
    [InlineData("bin/streamline/sl.interposer.dll", true)]
    [InlineData("mfg/dlssg_to_fsr3.dll", true)]
    [InlineData("USER.PS1", true)]
    [InlineData("user.env", true)]
    [InlineData("bin/larp.exe", false)]
    [InlineData("bin/launch.ps1", false)]
    [InlineData("database/x", false)]
    [InlineData("bin/streamline-readme.txt", false)]
    public void UpdatePolicy_PreservesUserStateOnly(string path, bool preserved)
    {
        Assert.Equal(preserved, RuntimeUpdatePolicy.IsPreserved(path));
    }

    [Fact]
    public void UpdatePolicy_AlsoPreservesTheManifestsOverrideFile()
    {
        Assert.False(RuntimeUpdatePolicy.IsPreserved("my-overrides.env"));
        Assert.True(RuntimeUpdatePolicy.IsPreserved("my-overrides.env", "my-overrides.env"));
    }

    [Fact]
    public void Parser_ReservesTheLegacyFolderName()
    {
        string json = File.ReadAllText(Path.Combine(RuntimeTestData.CatalogDirectory, "larp-amd.json"))
            .Replace("\"id\": \"larp-amd\"", "\"id\": \"larp\"", StringComparison.Ordinal);

        Result<RuntimeManifest> parsed = RuntimeManifestParser.Parse(json);

        Assert.True(parsed.IsFailure);
        Assert.Contains("reserved", parsed.Error!.Message, StringComparison.Ordinal);
    }
}
