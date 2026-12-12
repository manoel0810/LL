using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Runtimes;
using LL.Core.Updates;
using LL.Infrastructure.Runtimes;
using LL.Infrastructure.System;
using Xunit;

namespace LL.Tests.Runtimes;

/// <summary>What each runtime of the catalog reads, as its source at the release tag shows it.</summary>
public sealed class RuntimeConfigCorrectnessTests : IDisposable
{
    private const string Bin = @"C:\rt\bin";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "ll-rtcfg-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static IniDocument Ini(string text)
    {
        Result<IniDocument> parsed = IniParser.Parse(text);
        Assert.True(parsed.IsSuccess);
        return parsed.Value;
    }

    [Fact]
    public void LarpCity_TranslatesOnlyWhatItsScriptReads()
    {
        // larpcity/larp v1.3.0 bin/launch.ps1: frame_rate (60 when left out), fsr_fg_version, the DLSS / FSR folders.
        IReadOnlyDictionary<string, string> city = LarpCityOptionsEnvironmentMapper.Build(
            Ini("frame_rate = 40\nstream_budget = default\nfsr_fg_version = 3.1\n"), Bin).Variables;
        Assert.Equal("40", city["LARP_FRAME_RATE"]);
        Assert.Equal("3.1", city["LARP_FSR_FG_VERSION"]);
        Assert.Equal(Path.Combine(Bin, "dlss"), city["LARP_DLSS_PATH"]);
        Assert.DoesNotContain("LARP_PRELOAD_THREADS", city.Keys);
        Assert.Equal("60", LarpCityOptionsEnvironmentMapper.Build(Ini("stream_budget = 2000\n"), Bin).Variables["LARP_FRAME_RATE"]);

        // larp-amd's keys mean nothing to LarpCity (they forced LARP_PRELOAD_THREADS=max before).
        IReadOnlyDictionary<string, string> foreign = RuntimeOptionsEnvironment.Build(
            RuntimeAdapterFamily.LarpCity, Ini("frame_rate = 60\ncompile_threads = max\ncpu_cores = ccd\nbyte_views = off\n"), Bin, xessAvailable: false).Variables;
        Assert.Equal(["LARP_DLSS_PATH", "LARP_FRAME_RATE", "LARP_FSR_PATH"], foreign.Keys.Order(StringComparer.Ordinal));

        // MiniXS ships no options.ini: only the folders.
        Assert.Equal(2, LarpCityOptionsEnvironmentMapper.Build(null, Bin).Variables.Count);
    }

    [Fact]
    public void Neo_TranslatesItsOwnKeys_PerPackage()
    {
        // LarpCity Neo neo-t6 apps/launcher/launch.cpp, AMD package (it ships fsr_fg_version).
        IReadOnlyDictionary<string, string> amd = LarpCityOptionsEnvironmentMapper.Build(Ini(
            "frame_rate = 120\nfsr_fg_version = default\nheap_first_lane = on\ncoherent_views = off\nno_live_quads = on\ncores = ccd\npreload_threads = auto\ngraphics_mode = default\n"), Bin).Variables;
        Assert.Equal("120", amd["LARP_FRAME_RATE"]);
        Assert.Equal("1", amd["LARP_HEAP_FIRST_LANE"]);
        Assert.Equal("0", amd["LARP_COHERENT_VIEWS"]);
        Assert.Equal("all", amd["LARP_NO_LIVE_QUADS"]);
        Assert.Equal("ccd", amd["LARP_CORES"]);
        Assert.DoesNotContain("LARP_PRELOAD_THREADS", amd.Keys);
        Assert.DoesNotContain("LARP_FSR_FG_VERSION", amd.Keys);

        // NVIDIA package: pipeline_misses; a graphics mode drops the values the file ships with.
        IReadOnlyDictionary<string, string> nvidia = LarpCityOptionsEnvironmentMapper.Build(Ini(
            "frame_rate = 60\npreload_threads = high\npipeline_misses = worker\ngraphics_mode = low\nheap_first_lane = on\n"), Bin).Variables;
        Assert.Equal("low", nvidia["LARP_GRAPHICS_MODE"]);
        Assert.Equal("1", nvidia["LARP_ASYNC_PIPELINES"]);
        Assert.DoesNotContain("LARP_FRAME_RATE", nvidia.Keys);
        Assert.DoesNotContain("LARP_PRELOAD_THREADS", nvidia.Keys);
        Assert.DoesNotContain("LARP_HEAP_FIRST_LANE", nvidia.Keys);
    }

    [Fact]
    public void CatalogOnlyForks_FollowLarpAmdOnlyWhenTheyShipAnOptionsFile()
    {
        Assert.Equal(2, RuntimeOptionsEnvironment.Build(RuntimeAdapterFamily.GenericLarp, null, Bin, false).Variables.Count);
        Assert.Equal("8", RuntimeOptionsEnvironment.Build(RuntimeAdapterFamily.GenericLarp, Ini("pipeline_wait = 8\n"), Bin, false).Variables["LARP_PIPELINE_WAIT_MS"]);
        Assert.Equal("8", RuntimeOptionsEnvironment.Build(RuntimeAdapterFamily.LarpAmd, Ini("pipeline_wait = 8\n"), Bin, false).Variables["LARP_PIPELINE_WAIT_MS"]);
        Assert.DoesNotContain("LARP_BYTE_VIEWS", RuntimeOptionsEnvironment.Build(RuntimeAdapterFamily.LarpAmd, Ini("byte_views = off\n"), Bin, false).Variables.Keys);
    }

    [Fact]
    public void FirstOptionsFile_IsThePackages_WithTheSharedValuesOfItsKeys()
    {
        string seeded = RuntimeConfigIsolation.SeedOptions(
            "; LarpCity\nframe_rate = 60\nstream_budget = default\nfsr_fg_version = default\n",
            "frame_rate = 40\ncompile_threads = max\nstream_budget = 3000\n");

        IniDocument doc = Ini(seeded);
        Assert.Equal("40", doc.GetValue("frame_rate"));
        Assert.Equal("3000", doc.GetValue("stream_budget"));
        Assert.Null(doc.GetValue("compile_threads"));
        Assert.Contains("; LarpCity", seeded, StringComparison.Ordinal);
        Assert.Equal("frame_rate = 60\n", RuntimeConfigIsolation.SeedOptions("frame_rate = 60\n", null));

        Assert.True(RuntimeConfigIsolation.TakesSharedFile(RuntimeIds.LarpAmd, "options.ini"));
        Assert.True(RuntimeConfigIsolation.TakesSharedFile(RuntimeIds.Vodka, "controls.ini"));
        Assert.False(RuntimeConfigIsolation.TakesSharedFile(RuntimeIds.Vodka, "options.ini"));
        Assert.False(RuntimeConfigIsolation.TakesSharedFile(RuntimeIds.LarpCity, "launcher.ini"));
    }

    [Fact]
    public async Task Store_SeedsEachRuntimeFromItsOwnPackage()
    {
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        Directory.CreateDirectory(paths.DataDirectory);
        await File.WriteAllTextAsync(Path.Combine(paths.DataDirectory, "options.ini"), "frame_rate = 40\ncompile_threads = max\n");
        RuntimeConfigStore store = new(paths);

        string cityRoot = Path.Combine(paths.RuntimesRootDirectory, "larpcity", "windows-amd", "v1.3.0");
        Directory.CreateDirectory(cityRoot);
        await File.WriteAllTextAsync(Path.Combine(cityRoot, "options.ini"), "frame_rate = 60\nfsr_fg_version = default\n");
        LocalLarpInstallation city = Managed(paths, cityRoot, "larpcity/windows-amd/v1.3.0", RuntimeIds.LarpCity);

        string vodkaRoot = Path.Combine(paths.RuntimesRootDirectory, "vodka", "v0.7.0");
        Directory.CreateDirectory(vodkaRoot);
        LocalLarpInstallation vodka = Managed(paths, vodkaRoot, "vodka/v0.7.0", RuntimeIds.Vodka);

        Assert.True((await store.EnsureAsync(city)).IsSuccess);
        Assert.True((await store.EnsureAsync(vodka)).IsSuccess);

        IniDocument cityOptions = Ini(await File.ReadAllTextAsync(city.OptionsIniPath));
        Assert.Equal("40", cityOptions.GetValue("frame_rate"));
        Assert.Equal("default", cityOptions.GetValue("fsr_fg_version"));
        Assert.Null(cityOptions.GetValue("compile_threads"));
        Assert.False(File.Exists(vodka.OptionsIniPath)); // VODKA has no options.ini; larp-amd's is not its
    }

    [Theory]
    [InlineData("auto", null)]
    [InlineData("", null)]
    [InlineData("off", "off")]
    [InlineData("FF2E7E", "FF2E7E")]
    public void Lightbar_GameLightPassesNothing_OffTurnsItOff_OnEveryFamily(string stored, string? expected)
    {
        LaunchProfile profile = LaunchProfile.Default with { DualSenseLightbar = stored };

        foreach (string id in new[] { RuntimeIds.LarpAmd, RuntimeIds.LarpCity })
        {
            RuntimeManifest manifest = RuntimeTestData.LoadBundled(id);
            Result<LarpInvocationPlan> plan = id == RuntimeIds.LarpAmd
                ? RuntimeLaunchPlanner.BuildLarpAmdLineage(manifest, profile, @"D:\Game\game.exe", RuntimeLaunchContext.None)
                : RuntimeLaunchPlanner.BuildLarpCity(manifest, profile, @"D:\Game\game.exe", RuntimeLaunchContext.None);
            Assert.True(plan.IsSuccess, plan.Error?.Message);
            Assert.Equal(expected, plan.Value.EnvironmentVariables.GetValueOrDefault("LARP_DS_LIGHTBAR"));
        }

        Assert.Equal("auto", LaunchProfile.Default.DualSenseLightbar);
    }

    [Fact]
    public void LightbarMigration_KeepsTheGamesLightOnLarpCity_Once()
    {
        LaunchProfile off = LaunchProfile.Default with { DualSenseLightbar = "off" };
        UserSettings legacy = new UserSettings { Profile = off }
            .WithProfile(RuntimeIds.LarpCity, off)
            .WithProfile(RuntimeIds.Vodka, off);

        UserSettings migrated = legacy.MigrateLightbar(id => id == RuntimeIds.LarpCity);

        Assert.Equal(1, migrated.LightbarModesVersion);
        Assert.Equal("auto", migrated.ResolveProfile(RuntimeIds.LarpCity).DualSenseLightbar);
        Assert.Equal("off", migrated.ResolveProfile(RuntimeIds.Vodka).DualSenseLightbar);
        Assert.Equal("off", migrated.Profile.DualSenseLightbar); // larp-amd showed and meant "off"

        // A later explicit "off" stays.
        UserSettings chosen = migrated.WithProfile(RuntimeIds.LarpCity, off);
        Assert.Equal("off", chosen.MigrateLightbar(_ => true).ResolveProfile(RuntimeIds.LarpCity).DualSenseLightbar);
    }

    [Fact]
    public void UnreadVariables_AreNotPassed_AndTheManifestSaysSo()
    {
        RuntimeManifest vodka = RuntimeTestData.LoadBundled(RuntimeIds.Vodka);
        Assert.False(vodka.Reads("LARP_MOUSE_SENS"));
        Assert.False(vodka.Reads("LARP_EXPOSURE"));
        Assert.True(vodka.Reads("LARP_HDR"));

        LaunchProfile profile = LaunchProfile.Default with { MouseSensitivity = 2.0, LowLatency = LowLatencyMode.On };
        Result<LarpInvocationPlan> plan = RuntimeLaunchPlanner.BuildLarpAmdLineage(vodka, profile, @"D:\Game\game.exe", RuntimeLaunchContext.None);
        Assert.True(plan.IsSuccess);
        Assert.DoesNotContain("LARP_MOUSE_SENS", plan.Value.EnvironmentVariables.Keys);
        Assert.DoesNotContain("LARP_EXPOSURE", plan.Value.EnvironmentVariables.Keys);
        Assert.Contains("LARP_HDR", plan.Value.EnvironmentVariables.Keys);

        Assert.False(RuntimeTestData.LoadBundled(RuntimeIds.MiniXS).Reads("LARP_ANTILAG2"));
        Assert.True(RuntimeTestData.LoadBundled(RuntimeIds.LarpAmd).Reads("LARP_ANTILAG2"));

        string json = File.ReadAllText(Path.Combine(RuntimeTestData.CatalogDirectory, "vodka.json"))
            .Replace("\"LARP_EXPOSURE\"", "\"LARP_DATA_DIR\"", StringComparison.Ordinal);
        Assert.True(RuntimeManifestParser.Parse(json).IsFailure);
    }

    [Fact]
    public void ProfileValues_OnlyUpdateKeysThePackageDeclares_AndNeverCreateAFileForAnotherRuntime()
    {
        Dictionary<string, string> values = new() { ["stream_budget"] = "3000", ["xess_fg"] = "2", ["fg_proxy"] = "on" };

        // larp-amd 4.7.1's launch2.ps1 stops at a key it does not know: an older package without fg_proxy keeps none.
        IniDocument package = Ini("; shipped\nstream_budget = default\nxess_fg = off\ngpu_debug = on\n");
        IReadOnlyList<string> set = OptionsIniUpdate.Apply(package, fileExists: true, RuntimeAdapterFamily.LarpAmd, values);
        Assert.Equal(["stream_budget", "xess_fg"], set);
        string written = IniParser.Serialize(package);
        Assert.Contains("; shipped", written, StringComparison.Ordinal);
        Assert.Contains("gpu_debug = on", written, StringComparison.Ordinal);
        Assert.DoesNotContain("fg_proxy", written, StringComparison.Ordinal);

        // Nothing changes: nothing to write.
        Assert.Empty(OptionsIniUpdate.Apply(package, true, RuntimeAdapterFamily.LarpAmd, new Dictionary<string, string> { ["xess_fg"] = "2" }));

        // No file: larp-amd gets LL's keys, a LarpCity or catalog-only runtime gets no file at all.
        Assert.Equal(3, OptionsIniUpdate.Apply(IniDocument.Empty(), false, RuntimeAdapterFamily.LarpAmd, values).Count);
        Assert.Empty(OptionsIniUpdate.Apply(IniDocument.Empty(), false, RuntimeAdapterFamily.LarpCity, values));
        Assert.Empty(OptionsIniUpdate.Apply(IniDocument.Empty(), false, RuntimeAdapterFamily.GenericLarp, values));
    }

    [Fact]
    public void AntiLag2_IsAnOptionLlSets_OnTheRuntimeOptionsPage()
    {
        Assert.Equal("LARP_ANTILAG2", RuntimeOptionOverrides.SettingsEnvironment["antilag2"]);
    }

    private static LocalLarpInstallation Managed(WorkspacePaths paths, string root, string id, string runtimeId) => new(
        id,
        id,
        root,
        Path.Combine(root, "bin", "larp.exe"),
        paths.DataDirectory,
        Path.Combine(paths.GetInstallationConfigDirectory(root, isManaged: true), "options.ini"),
        IsManaged: true,
        RuntimeId: runtimeId);
}
