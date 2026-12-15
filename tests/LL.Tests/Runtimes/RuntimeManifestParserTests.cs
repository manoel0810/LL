using LL.Core.Common;
using LL.Core.Hardware;
using LL.Core.Runtimes;
using LL.Core.Updates;
using Xunit;

namespace LL.Tests.Runtimes;

public sealed class RuntimeManifestParserTests
{
    private const string MinimalValid = """
        {
          "schemaVersion": 1,
          "id": "vida-larp",
          "displayName": "VIda-LARP",
          "source": { "kind": "github", "owner": "someone", "repository": "vida-larp" },
          "channels": [
            { "id": "windows", "labelKey": "runtime_channel.windows", "os": ["Windows"], "gpuVendors": ["Amd", "Nvidia"],
              "fullAssetPattern": "^vida-.*\\.zip$" }
          ],
          "packageLayout": { "executableRelativePaths": ["bin/larp.exe"] }
        }
        """;

    [Fact]
    public void Parse_SetupStep_KeepsTheScriptArgumentsAndCompletionFiles()
    {
        string json = MinimalValid.Replace(
            "\"packageLayout\": { \"executableRelativePaths\": [\"bin/larp.exe\"] }",
            "\"packageLayout\": { \"executableRelativePaths\": [\"vida.exe\"], \"setup\": { \"script\": \"scripts/get.ps1\", \"arguments\": [\"-Destination\", \"{installDir}\", \"-Components\", \"D3D12,DLSS\"], \"completedWhenFilesExist\": [\"D3D12/D3D12Core.dll\"] } }",
            StringComparison.Ordinal);

        Result<RuntimeManifest> parsed = RuntimeManifestParser.Parse(json);

        Assert.True(parsed.IsSuccess, parsed.Error?.Message);
        RuntimeSetupStep setup = parsed.Value.PackageLayout.Setup!;
        Assert.Equal("scripts/get.ps1", setup.ScriptRelativePath);
        Assert.Equal(["-Destination", RuntimeSetupStep.InstallDirectoryToken, "-Components", "D3D12,DLSS"], setup.Arguments);
        Assert.Equal(["D3D12/D3D12Core.dll"], setup.CompletedWhenFilesExist);
    }

    [Theory]
    [InlineData("\"script\": \"../get.ps1\", \"completedWhenFilesExist\": [\"a.dll\"]")]
    [InlineData("\"script\": \"C:/get.ps1\", \"completedWhenFilesExist\": [\"a.dll\"]")]
    [InlineData("\"script\": \"scripts/get.cmd\", \"completedWhenFilesExist\": [\"a.dll\"]")]
    [InlineData("\"script\": \"scripts/get.ps1\", \"arguments\": [\"; Remove-Item x\"], \"completedWhenFilesExist\": [\"a.dll\"]")]
    [InlineData("\"script\": \"scripts/get.ps1\", \"arguments\": [\"$(calc)\"], \"completedWhenFilesExist\": [\"a.dll\"]")]
    [InlineData("\"script\": \"scripts/get.ps1\"")]
    public void Parse_SetupStep_RejectsScriptsOutsideThePackageAndShellText(string setupBody)
    {
        string json = MinimalValid.Replace(
            "\"packageLayout\": { \"executableRelativePaths\": [\"bin/larp.exe\"] }",
            $"\"packageLayout\": {{ \"executableRelativePaths\": [\"bin/larp.exe\"], \"setup\": {{ {setupBody} }} }}",
            StringComparison.Ordinal);

        Result<RuntimeManifest> parsed = RuntimeManifestParser.Parse(json);

        Assert.True(parsed.IsFailure);
        Assert.Contains("packageLayout.setup", parsed.Error!.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("forgejo", "https://git.example.org", "https://git.example.org/")]
    [InlineData("gitea", "https://git.example.org/", "https://git.example.org/")]
    [InlineData("Forgejo", "https://git.example.org:8443", "https://git.example.org:8443/")]
    public void Parse_ForgejoSource_KeepsTheServersOrigin(string kind, string baseUrl, string expected)
    {
        string json = MinimalValid.Replace(
            "\"source\": { \"kind\": \"github\",",
            $"\"source\": {{ \"kind\": \"{kind}\", \"baseUrl\": \"{baseUrl}\",",
            StringComparison.Ordinal);

        Result<RuntimeManifest> parsed = RuntimeManifestParser.Parse(json);

        Assert.True(parsed.IsSuccess, parsed.Error?.Message);
        Assert.Equal(RuntimeSourceKind.Forgejo, parsed.Value.Source.Kind);
        Assert.Equal(new Uri(expected), parsed.Value.Source.BaseUrl);
    }

    [Theory]
    [InlineData("forgejo", null)]
    [InlineData("forgejo", "http://git.example.org")]
    [InlineData("forgejo", "https://git.example.org/api/v1")]
    [InlineData("forgejo", "https://user:pw@git.example.org")]
    [InlineData("forgejo", "https://git.example.org/?x=1")]
    [InlineData("github", "https://git.example.org")]
    public void Parse_ForgejoSource_RejectsAnythingButAnHttpsOrigin(string kind, string? baseUrl)
    {
        string baseUrlJson = baseUrl is null ? string.Empty : $"\"baseUrl\": \"{baseUrl}\",";
        string json = MinimalValid.Replace(
            "\"source\": { \"kind\": \"github\",",
            $"\"source\": {{ \"kind\": \"{kind}\", {baseUrlJson}",
            StringComparison.Ordinal);

        Result<RuntimeManifest> parsed = RuntimeManifestParser.Parse(json);

        Assert.True(parsed.IsFailure);
        Assert.Contains("source.baseUrl", parsed.Error!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BundledLarpCity_PointsAtItsForgejoServer()
    {
        RuntimeSource source = RuntimeTestData.LoadBundled(RuntimeIds.LarpCity).Source;

        Assert.Equal(RuntimeSourceKind.Forgejo, source.Kind);
        Assert.Equal(new Uri("https://git.larpcity.xyz/"), source.BaseUrl);
        Assert.Equal(("larpcity", "larp"), (source.Owner, source.Repository));
    }

    [Theory]
    [InlineData(RuntimeIds.LarpAmd, RuntimeAdapterFamily.LarpAmd, 1)]
    [InlineData(RuntimeIds.LarpCity, RuntimeAdapterFamily.LarpCity, 4)]
    [InlineData(RuntimeIds.LarpCityNeo, RuntimeAdapterFamily.LarpCity, 2)]
    public void BundledCatalogFiles_AreValid(string id, RuntimeAdapterFamily family, int channelCount)
    {
        RuntimeManifest manifest = RuntimeTestData.LoadBundled(id);

        Assert.Equal(id, manifest.Id);
        Assert.Equal(family, manifest.AdapterFamily);
        Assert.Equal(channelCount, manifest.Channels.Count);
        Assert.True(manifest.IsBuiltIn);
        Assert.Contains("bin/larp.exe", manifest.PackageLayout.ExecutableRelativePaths);
    }

    [Fact]
    public void BundledLarpCity_ExposesCapabilitiesAndExtraOptions()
    {
        RuntimeManifest city = RuntimeTestData.LoadBundled(RuntimeIds.LarpCity);

        Assert.True(city.Capabilities.SupportsIncrementalUpdate);
        Assert.True(city.Capabilities.SupportsCardBudgetFlag);
        Assert.Equal("user.env", city.PackageLayout.UserOverrideFile);
        RuntimeExtraOption cvv = Assert.Single(city.ExtraOptions, static o => o.Key == "LARP_CVV");
        Assert.Equal(RuntimeOptionType.Bool, cvv.Type);
        Assert.Equal([GpuVendor.Nvidia], cvv.GpuVendors);
        Assert.Equal([HostOs.Linux], Assert.Single(city.ExtraOptions, static o => o.Key == "LARP_WIN11").OperatingSystems);
    }

    [Fact]
    public void BundledLarpAmd_ChangelogRulesMatchLegacyParser()
    {
        RuntimeManifest amd = RuntimeTestData.LoadBundled(RuntimeIds.LarpAmd);
        Assert.Equal(ChangelogParser.LarpAmdRules, amd.ChangelogRules);
        Assert.False(amd.Capabilities.SupportsIncrementalUpdate);
    }

    [Fact]
    public void Parse_MinimalForkFile_DefaultsToGenericAdapterAndBadgeFromName()
    {
        Result<RuntimeManifest> parsed = RuntimeManifestParser.Parse(MinimalValid);

        Assert.True(parsed.IsSuccess, parsed.Error?.Message);
        RuntimeManifest m = parsed.Value;
        Assert.Equal(RuntimeAdapterFamily.GenericLarp, m.AdapterFamily);
        Assert.Equal("VIda-LARP", m.BadgeShort);
        Assert.False(m.IsBuiltIn);
        Assert.Same(RuntimeCapabilities.None, m.Capabilities);
        Assert.Empty(m.ExtraOptions);
        Assert.Empty(m.Channels[0].ChecksumAssetNames);
        Assert.Equal([HostOs.Windows], m.Channels[0].OperatingSystems);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("null")]
    public void Parse_UnreadableText_Fails(string json)
    {
        Result<RuntimeManifest> parsed = RuntimeManifestParser.Parse(json);
        Assert.True(parsed.IsFailure);
        Assert.Equal("runtime_catalog.invalid_manifest", parsed.Error!.Code);
    }

    [Fact]
    public void Parse_ReportsEveryProblemAtOnce()
    {
        const string json = """
            {
              "schemaVersion": 2,
              "id": "Bad Id",
              "adapterFamily": "mystery",
              "accentToken": "#FF0000",
              "source": { "kind": "gitlab", "owner": "a b", "repository": "", "homepageUrl": "http://insecure.example" },
              "channels": [
                { "id": "dup", "labelKey": "x", "os": ["Windows", "Amiga"], "gpuVendors": [], "fullAssetPattern": "([" },
                { "id": "dup", "labelKey": "", "os": ["Linux"], "gpuVendors": ["Amd"], "fullAssetPattern": "^a$",
                  "checksumAssetNames": ["../SHA256SUMS"] }
              ],
              "packageLayout": { "executableRelativePaths": ["../../evil.exe"], "requiredDirectories": ["C:\\Windows"] },
              "extraOptions": [
                { "key": "PATH", "type": "string", "section": "graphics", "default": "x", "labelKey": "opt.path" },
                { "key": "LARP_MODE", "type": "enum", "section": "nowhere", "default": "c", "values": ["a", "b"], "labelKey": "opt.mode" },
                { "key": "LARP_FLAG", "type": "bool", "section": "graphics", "default": "yes", "labelKey": "opt.flag" }
              ]
            }
            """;

        Result<RuntimeManifest> parsed = RuntimeManifestParser.Parse(json);

        Assert.True(parsed.IsFailure);
        string message = parsed.Error!.Message;
        foreach (string expected in new[]
        {
            "schemaVersion must be 1", "id must be", "displayName is required", "adapterFamily 'mystery'",
            "accentToken", "source.kind 'gitlab'", "valid repository names", "https URL", "unknown value 'Amiga'",
            "gpuVendors must list", "fullAssetPattern is not a valid regex", "declared twice", "labelKey is required",
            "plain file names", "'../../evil.exe'", "C:\\Windows", "LARP_* variable", "section must be",
            "default must be one of its values", "default must be \"0\" or \"1\""
        })
        {
            Assert.Contains(expected, message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Parse_AcceptsCommentsAndTrailingCommas()
    {
        string json = MinimalValid.Replace("\"displayName\": \"VIda-LARP\",", "// fork\n  \"displayName\": \"VIda-LARP\",", StringComparison.Ordinal)
            .Replace("\"bin/larp.exe\"]", "\"bin/larp.exe\",]", StringComparison.Ordinal);

        Assert.True(RuntimeManifestParser.Parse(json).IsSuccess);
    }

    [Fact]
    public void Parse_ReadsDownFlag_AndDefaultsToFalse()
    {
        Result<RuntimeManifest> defaultManifest = RuntimeManifestParser.Parse(MinimalValid);
        Assert.True(defaultManifest.IsSuccess);
        Assert.False(defaultManifest.Value.IsDown);

        string downJson = MinimalValid.Replace("\"displayName\": \"VIda-LARP\",", "\"down\": true,\n  \"displayName\": \"VIda-LARP\",", StringComparison.Ordinal);
        Result<RuntimeManifest> downManifest = RuntimeManifestParser.Parse(downJson);
        Assert.True(downManifest.IsSuccess);
        Assert.True(downManifest.Value.IsDown);
    }
}
