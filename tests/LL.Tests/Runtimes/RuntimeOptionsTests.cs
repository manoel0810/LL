using LL.App.Services;
using LL.App.ViewModels;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Hardware;
using LL.Core.Localization;
using LL.Core.Runtimes;
using LL.Core.Updates;
using LL.Infrastructure.Configuration;
using LL.Infrastructure.Execution;
using LL.Infrastructure.Runtimes;
using LL.Infrastructure.System;
using NSubstitute;
using Xunit;

namespace LL.Tests.Runtimes;

/// <summary>
/// The options a runtime's own launcher declares (larp-amd 4.7's <c>launcher-options.json</c>): parsing, the rules its
/// launcher applies, the files they are written to, what reaches <c>larp.exe</c> at launch, and the page that edits them.
/// </summary>
public sealed class RuntimeOptionsTests : IDisposable
{
    /// <summary>A cut of larp-amd 4.7's file: each kind of row it has.</summary>
    internal const string Manifest = """
        {
         "tabs": [
          { "name": "Play", "group": "", "hidden": true, "sections": [ { "name": "Shaders", "rows": [
            { "k": "pipeline_hold", "src": "options", "l": "Load all shaders", "c": ["all", "drawn"] } ] } ] },
          { "name": "Display", "group": "In-game options", "sections": [ { "name": "Output", "rows": [
            { "k": "frame_rate", "src": "settings", "l": "Frame-rate cap", "c": ["default", "30", "60"], "rec": "60" },
            { "k": "sync_interval", "src": "settings", "l": "V-Sync interval", "c": ["default", "1", "2"],
              "needs": { "id": "settings:frame_rate", "on": ["0"], "why": "Only works with the cap off." } },
            { "k": "exposure", "src": "settings", "l": "Exposure (EV)", "c": ["-1", "0", "1"], "slider": true, "dflt": "0" },
            { "k": "borderless", "src": "settings", "l": "Borderless", "c": ["off", "on"], "dflt": "off" } ] } ] },
          { "name": "Upscaling and frames", "group": "In-game options", "sections": [ { "name": "Upscaler", "rows": [
            { "k": "upscaler", "src": "settings", "l": "Upscaler", "c": ["default", "off", "dlss", "fsr"], "cardChoices": { "dlss": "nvidia" } },
            { "k": "reflex", "src": "settings", "l": "NVIDIA Reflex", "c": ["off", "on", "boost"], "card": "nvidia", "dflt": "on" },
            { "k": "antilag2", "src": "settings", "l": "AMD Anti-Lag 2", "c": ["off", "on"], "card": "amd", "dflt": "off" },
            { "k": "later", "src": "settings", "l": "Soon", "c": ["off", "on"], "soon": true } ] } ] },
          { "name": "Controls", "group": "In-game options", "sections": [ { "name": "Keys", "rows": [
            { "k": "move_up", "src": "controls", "l": "Move forward", "free": true, "ph": "W" } ] } ] },
          { "name": "Maintenance", "group": "When something is wrong", "sections": [ { "name": "Fixes", "rows": [
            { "k": "stream_budget", "src": "options", "l": "Streaming memory", "c": ["default", "6000"], "custom": { "pattern": "^[1-9][0-9]{2,5}$", "ph": "MB" } },
            { "k": "pipeline_wait", "src": "options", "l": "Pipeline wait", "c": ["full", "8", "4"] },
            { "k": "perf_overlay", "src": "launcher", "l": "F9 panel at start", "c": ["off", "large", "small"], "restart": true },
            { "k": "defer_lists", "src": "launcher", "l": "Multi-threaded draw lists", "c": ["off", "on"], "dflt": "on" },
            { "k": "advanced", "src": "launcher", "l": "Advanced switches", "free": true, "ph": "none" },
            { "k": "bad key", "src": "options", "l": "Unsafe key", "c": ["a"] },
            { "k": "nowhere", "src": "registry", "l": "Unknown source", "c": ["a"] } ] } ] }
         ],
         "generated_from": "larp-game/src/settings.rs",
         "not_shown": []
        }
        """;

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ll-ropt-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private static RuntimeOptionsManifest Parsed() => RuntimeOptionsManifestParser.Parse(Manifest).Value;

    private static RuntimeOptionRow Row(string id) => Parsed().DistinctRows.Single(r => r.Id == id);

    [Fact]
    public void Parse_KeepsShownTabsAndUsableRows_WithTheirRules()
    {
        RuntimeOptionsManifest manifest = Parsed();

        Assert.Equal(["Display", "Upscaling and frames", "Controls", "Maintenance"], manifest.Tabs.Select(t => t.Name));
        Assert.DoesNotContain(manifest.DistinctRows, r => r.Key is "pipeline_hold" or "later" or "bad key" or "nowhere");

        RuntimeOptionRow sync = Row("settings:sync_interval");
        Assert.Equal("settings:frame_rate", sync.Needs!.OptionId);
        Assert.Equal(["0"], sync.Needs.On);
        Assert.Equal("Only works with the cap off.", sync.Needs.Why);

        Assert.Equal("60", Row("settings:frame_rate").Recommended);
        Assert.True(Row("settings:exposure").IsSlider);
        Assert.Equal(GpuVendor.Nvidia, Row("settings:reflex").Card);
        Assert.Equal(GpuVendor.Nvidia, Row("settings:upscaler").ChoiceCards["dlss"]);
        Assert.Equal("^[1-9][0-9]{2,5}$", Row("options:stream_budget").CustomPattern);
        Assert.True(Row("controls:move_up").IsFreeText);
        Assert.True(Row("launcher:perf_overlay").NeedsRestart);
        Assert.True(manifest.Declares(RuntimeOptionSource.Launcher));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"tabs\": 3}")]
    [InlineData("{\"tabs\": [{\"name\": \"Play\", \"hidden\": true, \"sections\": []}]}")]
    public void Parse_UnusableFiles_AreRefused(string json)
    {
        Result<RuntimeOptionsManifest> parsed = RuntimeOptionsManifestParser.Parse(json);

        Assert.True(parsed.IsFailure);
        Assert.Equal("runtime_options.invalid", parsed.Error!.Code);
    }

    [Fact]
    public void Rules_FollowTheRuntimesLauncher()
    {
        RuntimeOptionsManifest manifest = Parsed();
        RuntimeOptionFileSet files = new(
            new Dictionary<string, string> { ["frame_rate"] = "default", ["exposure"] = "default" },
            new Dictionary<string, string> { ["pipeline_wait"] = "8" },
            new Dictionary<string, string>(),
            new Dictionary<string, string> { ["perf_overlay"] = "small" });

        Dictionary<string, string> values = RuntimeOptionRules.ReadValues(manifest, files);

        Assert.Equal("default", values["settings:frame_rate"]);
        Assert.Equal("0", values["settings:exposure"]); // an untouched option shows its default choice
        Assert.Equal("off", values["settings:borderless"]);
        Assert.Equal("8", values["options:pipeline_wait"]);
        Assert.Equal("W", values["controls:move_up"]);
        Assert.Equal("small", values["launcher:perf_overlay"]);
        Assert.Equal("on", values["launcher:defer_lists"]);

        // V-Sync only counts with the cap off; "default" stands for the game's own value.
        RuntimeOptionRow sync = Row("settings:sync_interval");
        Assert.Equal("Only works with the cap off.", RuntimeOptionRules.IdleReason(sync, values, new Dictionary<string, string> { ["frame_rate"] = "30" }));
        Assert.Null(RuntimeOptionRules.IdleReason(sync, values, new Dictionary<string, string> { ["frame_rate"] = "0" }));

        Assert.True(RuntimeOptionRules.IsValid(Row("options:stream_budget"), "2750"));
        Assert.True(RuntimeOptionRules.IsValid(Row("options:stream_budget"), "default"));
        Assert.False(RuntimeOptionRules.IsValid(Row("options:stream_budget"), "lots"));
        Assert.True(RuntimeOptionRules.IsValid(Row("settings:frame_rate"), "default"));
        Assert.False(RuntimeOptionRules.IsValid(Row("options:pipeline_wait"), "9"));
        Assert.True(RuntimeOptionRules.IsValid(Row("controls:move_up"), "W, Up"));
        Assert.False(RuntimeOptionRules.IsValid(Row("controls:move_up"), "W ; rm"));

        Assert.False(RuntimeOptionRules.IsForCard(Row("settings:reflex"), GpuVendor.Amd));
        Assert.True(RuntimeOptionRules.IsForCard(Row("settings:reflex"), GpuVendor.Unknown));
        Assert.False(RuntimeOptionRules.IsChoiceForCard(Row("settings:upscaler"), "dlss", GpuVendor.Amd));
        Assert.True(RuntimeOptionRules.IsChoiceForCard(Row("settings:upscaler"), "fsr", GpuVendor.Amd));
    }

    [Fact]
    public void Files_ReplaceAKeyWhereItStands_AndAddNewSettingsUnderPicture()
    {
        IniDocument settings = IniParser.Parse("""
            ; comment kept
            [picture]
            frame_rate = 30

            [untested]
            map_msaa = default
            """).Value;

        RuntimeOptionFiles.Set(settings, "map_msaa", "on", RuntimeOptionFiles.SettingsSection);
        RuntimeOptionFiles.Set(settings, "frame_rate", "60", RuntimeOptionFiles.SettingsSection);
        RuntimeOptionFiles.Set(settings, "vrs_enabled", "off", RuntimeOptionFiles.SettingsSection);

        Assert.Equal("on", settings.GetValue("map_msaa", "untested"));
        Assert.Null(settings.GetValue("map_msaa", "picture"));
        Assert.Equal("60", settings.GetValue("frame_rate", "picture"));
        Assert.Equal("off", settings.GetValue("vrs_enabled", "picture"));
        Assert.Contains("; comment kept", IniParser.Serialize(settings), StringComparison.Ordinal);

        string launcher = RuntimeOptionFiles.WriteLauncher("s\nperf_overlay = large\n", new Dictionary<string, string> { ["defer_lists"] = "off" });
        Assert.Equal(["s", "defer_lists = off", "perf_overlay = large"], launcher.TrimEnd().Split(Environment.NewLine));
        Assert.Equal("x", RuntimeOptionFiles.WriteLauncher(null, new Dictionary<string, string>()).Trim());
        Assert.Equal("large", RuntimeOptionFiles.ReadLauncher(launcher)["perf_overlay"]);
        Assert.DoesNotContain("s", RuntimeOptionFiles.ReadLauncher(launcher).Keys);
    }

    [Fact]
    public void LauncherSwitches_MirrorLaunch2_WithItsDefaults()
    {
        Assert.Equal(new Dictionary<string, string> { ["LARP_DEFER_LISTS"] = "1" }, RuntimeLauncherSwitches.Build(new Dictionary<string, string>()));

        Dictionary<string, string> env = RuntimeLauncherSwitches.Build(new Dictionary<string, string>
        {
            ["perf_overlay"] = "small",
            ["defer_lists"] = "off",
            ["list_priority"] = "highest",
            ["unpack_threads"] = "8",
            ["advanced"] = "LARP_FOO=1; bar = two; LARP_DATA_DIR=C:\\elsewhere; broken"
        });

        Assert.Equal(
            new Dictionary<string, string>
            {
                ["LARP_PERF_OVERLAY"] = "mini",
                ["LARP_THIN_PRIORITY"] = "highest",
                ["LARP_DSTORAGE_WORKERS"] = "8",
                ["LARP_FOO"] = "1",
                ["LARP_BAR"] = "two"
            },
            env);
    }

    [Fact]
    public void Overrides_HideWhatLlSetsItself()
    {
        string[] written = ["stream_budget", "wave_lanes"];
        Dictionary<string, string> env = new() { ["LARP_EXPOSURE"] = "0" };

        Assert.True(RuntimeOptionOverrides.IsSetByLauncher(Row("options:stream_budget"), written, env));
        Assert.False(RuntimeOptionOverrides.IsSetByLauncher(Row("options:pipeline_wait"), written, env));
        Assert.True(RuntimeOptionOverrides.IsSetByLauncher(Row("settings:exposure"), written, env));
        Assert.False(RuntimeOptionOverrides.IsSetByLauncher(Row("settings:frame_rate"), written, env));
        Assert.False(RuntimeOptionOverrides.IsSetByLauncher(Row("launcher:perf_overlay"), written, env));
    }

    [Fact]
    public void OptionsMapper_TakesLarp47Keys_OnlyWhereTheFileNamesThem()
    {
        IniDocument ini = IniParser.Parse("""
            fg_record = on
            fg_car_fix = off
            fg_edge_fix = off
            record_priority = all
            join_wake = on
            game_taa = auto
            """).Value;

        IReadOnlyDictionary<string, string> env = LarpOptionsEnvironmentMapper.Build(ini, @"C:\larp\bin", xessAvailable: false, @"C:\larp\logs").Variables;

        Assert.Equal(Path.Combine(@"C:\larp\logs", "fg-record"), env["LARP_FG_RECORD"]);
        Assert.Equal("0", env["LARP_FG_CAR_FIX"]);
        Assert.Equal("0", env["LARP_FG_EDGE_FIX"]);
        Assert.Equal("all", env["LARP_RECORD_PRIORITY"]);
        Assert.Equal("1", env["LARP_JOIN_WAKE"]);

        // A file without them (any older runtime) starts with the current upstream defaults and nothing new.
        IReadOnlyDictionary<string, string> bare = LarpOptionsEnvironmentMapper.Build(null, @"C:\larp\bin", xessAvailable: false).Variables;
        Assert.DoesNotContain(bare.Keys, k => k is "LARP_FG_EDGE_FIX" or "LARP_RECORD_PRIORITY" or "LARP_KEEP_GAME_TAA" or "LARP_FSR_FG_PROXY" or "LARP_XESS_FG");
    }

    [Fact]
    public async Task Store_ReadsAndWritesEachOptionWhereTheRuntimeReadsIt()
    {
        LocalLarpInstallation installation = await CreateInstallationAsync();
        string data = installation.DataDirectoryPath;
        await File.WriteAllTextAsync(Path.Combine(data, "7952987A", "title-values.ini"), "frame_rate = 30\n");
        RuntimeOptionsStore store = new(new RuntimeConfigStore(Paths));
        string config = Paths.GetInstallationConfigDirectory(installation.RootPath, isManaged: true);

        Result<RuntimeOptionsSnapshot?> loaded = await store.LoadAsync(installation);
        Assert.True(loaded.IsSuccess);
        Assert.Equal("default", loaded.Value!.Values["settings:frame_rate"]);
        Assert.Equal("30", loaded.Value.GameDefaults["frame_rate"]);
        Assert.Equal("1", loaded.Value.OptionsEnvironment["LARP_D3D12_DRED"]);

        Result saved = await store.SaveAsync(installation, new Dictionary<string, string>
        {
            ["settings:frame_rate"] = "60",
            ["options:pipeline_wait"] = "8",
            ["controls:move_up"] = "W, Up",
            ["launcher:perf_overlay"] = "small"
        });

        Assert.True(saved.IsSuccess);
        // Everything lands in the installation's own configuration, never in the shared data folder.
        string settings = await File.ReadAllTextAsync(Path.Combine(config, "7952987A", "settings.ini"));
        Assert.DoesNotContain("frame_rate", await File.ReadAllTextAsync(Path.Combine(data, "7952987A", "settings.ini")), StringComparison.Ordinal);
        Assert.Contains("[picture]", settings, StringComparison.Ordinal);
        Assert.Contains("frame_rate = 60", settings, StringComparison.Ordinal);
        Assert.Contains("; the game's file", settings, StringComparison.Ordinal);
        Assert.Contains("pipeline_wait = 8", await File.ReadAllTextAsync(installation.OptionsIniPath), StringComparison.Ordinal);
        Assert.Contains("move_up = W, Up", await File.ReadAllTextAsync(Path.Combine(config, "controls.ini")), StringComparison.Ordinal);
        Assert.Equal(["x", "perf_overlay = small"], (await File.ReadAllTextAsync(Path.Combine(config, "launcher.ini"))).TrimEnd().Split(Environment.NewLine));

        Result refused = await store.SaveAsync(installation, new Dictionary<string, string> { ["options:x"] = "a\nb = c" });
        Assert.True(refused.IsFailure);
        Assert.True((await store.SaveAsync(installation, new Dictionary<string, string> { ["../evil:k"] = "1" })).IsFailure);

        // A runtime without the file has no options of its own.
        File.Delete(Path.Combine(installation.RootPath, "bin", RuntimeOptionsManifest.FileName));
        Assert.Null((await store.LoadAsync(installation)).Value);
    }

    [Fact]
    public async Task Runner_PassesTheLaunchersOwnSwitchesAndTheKeysFile()
    {
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        string bin = Path.Combine(paths.GetRuntimeDirectory("amd-4.7"), "bin");
        Directory.CreateDirectory(bin);
        Directory.CreateDirectory(paths.DataDirectory);
        await File.WriteAllTextAsync(Path.Combine(bin, "larp.exe"), "stub");
        await File.WriteAllTextAsync(Path.Combine(bin, RuntimeOptionsManifest.FileName), Manifest);
        await File.WriteAllTextAsync(Path.Combine(paths.DataDirectory, "launcher.ini"), "x\nperf_overlay = small\nadvanced = LARP_DATA_DIR=C:\\x\n");
        await File.WriteAllTextAsync(Path.Combine(paths.DataDirectory, "controls.ini"), "move_up = Up\n");
        string titleDir = Path.Combine(_tempDir, "game");
        Directory.CreateDirectory(titleDir);
        await File.WriteAllTextAsync(Path.Combine(titleDir, LarpConfigMapper.TitleExecutableName), "stub");

        IProcessExecutor executor = Substitute.For<IProcessExecutor>();
        ProcessStartSpec? spec = null;
        executor.RunAsync(Arg.Do<ProcessStartSpec>(s => spec = s), Arg.Any<IProgress<string>?>(), Arg.Any<CancellationToken>())
            .Returns(Result<ProcessExecutionResult>.Success(new ProcessExecutionResult(0, "ok", string.Empty)));
        // Off Windows larp.exe only runs through a compatibility wrapper (runner.wrapper_required without one).
        LarpRunnerOptions options = OperatingSystem.IsWindows() ? new LarpRunnerOptions() : new LarpRunnerOptions("/usr/bin/wine");
        LarpProcessRunner runner = new(executor, paths, options);

        Result<LarpRunOutcome> result = await runner.RunAsync("amd-4.7", LarpConfigMapper.BuildInvocationPlan(LaunchProfile.Default, titleDir).Value);

        Assert.True(result.IsSuccess, result.Error?.Message);
        IReadOnlyDictionary<string, string> env = spec!.EnvironmentVariables!;
        Assert.Equal("mini", env["LARP_PERF_OVERLAY"]);
        Assert.Equal("1", env["LARP_DEFER_LISTS"]);
        // The once-shared data/ files became this installation's own (config/larp/amd-4.7/).
        Assert.Equal(Path.Combine(paths.GetInstallationConfigDirectory(paths.GetRuntimeDirectory("amd-4.7"), isManaged: true), "controls.ini"), env["LARP_CONTROLS_INI"]);
        Assert.Equal(paths.DataDirectory, env["LARP_DATA_DIR"]);
    }

    [Fact]
    public async Task Page_ShowsTheRuntimesOptionsForThisCard_LeavesOutLlsOwn_AndSavesChanges()
    {
        LocalLarpInstallation installation = await CreateInstallationAsync();
        LauncherStateStore state = new(new FileConfigSerializer(), Substitute.For<IUserSettingsStore>(), Paths);
        state.UpdateHardware(new HardwareProfile(HostOs.Windows, "cpu", 16, 32768, 0, "Radeon", GpuVendor.Amd, GpuArchitecture.Unknown, 16384, null, null, false));
        RuntimeOptionsViewModel vm = new(state, new RuntimeOptionsStore(new RuntimeConfigStore(Paths)), new LocalizationResolver());

        await state.ApplyInstallationAsync(installation);
        await vm.ActivateAsync();

        Assert.True(vm.HasManifest, vm.EmptyText);
        Assert.Equal(["Display", "Upscaling and frames", "Controls", "Maintenance"], vm.Tabs.Select(t => t.Name));
        List<RuntimeOptionRowItem> all = [.. vm.Tabs.SelectMany(t => t.Groups).SelectMany(g => g.Rows)];
        Assert.DoesNotContain(all, r => r.Key == "reflex"); // NVIDIA only
        Assert.Contains(all, r => r.Key == "antilag2");
        Assert.DoesNotContain(all.Single(r => r.Key == "upscaler").Choices, c => c.Value == "dlss");

        // LL sets exposure (LARP_EXPOSURE) and stream_budget itself: not offered twice.
        vm.SearchText = "e";
        Assert.DoesNotContain(vm.VisibleGroups.SelectMany(g => g.Rows), r => r.Key is "exposure" or "stream_budget");
        Assert.True(vm.HasSetByLauncher);
        vm.SearchText = string.Empty;

        RuntimeOptionRowItem sync = all.Single(r => r.Key == "sync_interval");
        RuntimeOptionRowItem cap = all.Single(r => r.Key == "frame_rate");
        Assert.True(sync.IsIdle);
        Assert.Equal("60", cap.Choices.Single(c => c.Value == "60").Value);

        cap.SelectedChoice = cap.Choices.Single(c => c.Value == "60");
        RuntimeOptionRowItem wait = all.Single(r => r.Key == "pipeline_wait");
        wait.SelectedChoice = wait.Choices.Single(c => c.Value == "4");
        RuntimeOptionRowItem key = all.Single(r => r.Key == "move_up");
        key.TextValue = "Up";
        await vm.ActivateAsync(); // flushes what is pending, then reads the files again

        string config = Paths.GetInstallationConfigDirectory(installation.RootPath, isManaged: true);
        Assert.Contains("frame_rate = 60", await File.ReadAllTextAsync(Path.Combine(config, "7952987A", "settings.ini")), StringComparison.Ordinal);
        Assert.Contains("pipeline_wait = 4", await File.ReadAllTextAsync(installation.OptionsIniPath), StringComparison.Ordinal);
        Assert.Contains("move_up = Up", await File.ReadAllTextAsync(Path.Combine(config, "controls.ini")), StringComparison.Ordinal);
        Assert.Equal("60", vm.Tabs.SelectMany(t => t.Groups).SelectMany(g => g.Rows).Single(r => r.Key == "frame_rate").SelectedChoice!.Value);
    }

    [Fact]
    public async Task Page_WithoutTheFile_SaysTheRuntimeHasNoOptionsOfItsOwn()
    {
        LocalLarpInstallation installation = await CreateInstallationAsync();
        File.Delete(Path.Combine(installation.RootPath, "bin", RuntimeOptionsManifest.FileName));
        LauncherStateStore state = new(new FileConfigSerializer(), Substitute.For<IUserSettingsStore>(), new WorkspacePaths(_tempDir, _tempDir));
        RuntimeOptionsViewModel vm = new(state, new RuntimeOptionsStore(new RuntimeConfigStore(Paths)), new LocalizationResolver());

        await state.ApplyInstallationAsync(installation);
        await vm.ActivateAsync();

        Assert.False(vm.HasManifest);
        Assert.True(vm.HasNoManifest);
        Assert.Empty(vm.Tabs);
        Assert.NotEmpty(vm.EmptyText);
    }

    /// <summary>A downloaded 4.7: program under runtimes/, options.ini and the game's settings in the shared data/.</summary>
    [Fact]
    public async Task SavingTheProfile_KeepsThePackagesFile_AndLeavesAnUnreadableOneAlone()
    {
        LocalLarpInstallation installation = await CreateInstallationAsync();
        LauncherStateStore state = new(new FileConfigSerializer(), Substitute.For<IUserSettingsStore>(), Paths);
        await state.ApplyInstallationAsync(installation);
        Directory.CreateDirectory(Path.GetDirectoryName(installation.OptionsIniPath)!);
        await File.WriteAllTextAsync(installation.OptionsIniPath, "; shipped\nstream_budget = default\ngpu_debug = on\n");

        state.UpdateProfile(state.Profile with { StreamBudgetMb = 3000 });
        Assert.True((await state.SaveOptionsIniAsync()).IsSuccess);
        string saved = await File.ReadAllTextAsync(installation.OptionsIniPath);
        Assert.Contains("; shipped", saved, StringComparison.Ordinal);
        Assert.Contains("stream_budget = 3000", saved, StringComparison.Ordinal);
        Assert.Contains("gpu_debug = on", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("fg_proxy", saved, StringComparison.Ordinal); // not a key of this package

        const string Broken = "stream_budget = default\nthis line has no equals sign\n";
        await File.WriteAllTextAsync(installation.OptionsIniPath, Broken);
        Result refused = await state.SaveOptionsIniAsync();
        Assert.True(refused.IsFailure);
        Assert.Equal("options.unreadable", refused.Error!.Code);
        Assert.Equal(Broken, await File.ReadAllTextAsync(installation.OptionsIniPath));
    }

    private async Task<LocalLarpInstallation> CreateInstallationAsync()
    {
        string root = Path.Combine(_tempDir, "ws", "runtimes", "larp-amd", "amd-4.7");
        string data = Path.Combine(_tempDir, "ws", "data");
        Directory.CreateDirectory(Path.Combine(root, "bin"));
        Directory.CreateDirectory(Path.Combine(data, "7952987A"));
        await File.WriteAllTextAsync(Path.Combine(root, "bin", "larp.exe"), "stub");
        await File.WriteAllTextAsync(Path.Combine(root, "bin", RuntimeOptionsManifest.FileName), Manifest);
        await File.WriteAllTextAsync(Path.Combine(data, "options.ini"), "gpu_debug = on\n");
        await File.WriteAllTextAsync(Path.Combine(data, "7952987A", "settings.ini"), "; the game's file\n[picture]\nfirst_person = off\n");
        string options = Path.Combine(Paths.GetInstallationConfigDirectory(root, isManaged: true), "options.ini");
        return new LocalLarpInstallation("larp-amd/amd-4.7", "amd-4.7", root, Path.Combine(root, "bin", "larp.exe"), data, options, IsManaged: true);
    }

    private WorkspacePaths Paths => new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
}
