using LL.Core.Runtimes;
using LL.Core.Updates;
using LL.Infrastructure.Runtimes;
using LL.Infrastructure.System;
using Xunit;

namespace LL.Tests.Runtimes;

public sealed class RuntimeConfigIsolationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "ll-config-" + Guid.NewGuid().ToString("N"));
    private readonly WorkspacePaths _paths;
    private readonly RuntimeConfigStore _store;

    public RuntimeConfigIsolationTests()
    {
        _paths = new WorkspacePaths(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        _store = new RuntimeConfigStore(_paths);
        Directory.CreateDirectory(Path.Combine(_paths.DataDirectory, "7952987A"));
    }

    private string SharedSettings => Path.Combine(_paths.DataDirectory, RuntimeOptionFiles.SettingsRelativePath);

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

    [Fact]
    public void ConfigFolder_MirrorsTheInstallation_AndALocalFolderGetsItsOwn()
    {
        Assert.Equal(
            Path.Combine(_paths.ConfigRootDirectory, "larp-amd", "amd-4.7"),
            _paths.GetInstallationConfigDirectory(Path.Combine(_paths.RuntimesRootDirectory, "larp-amd", "amd-4.7"), isManaged: true));
        Assert.Equal(
            Path.Combine(_paths.ConfigRootDirectory, "larp", "amd-4.6.1"),
            _paths.GetInstallationConfigDirectory(_paths.GetRuntimeDirectory("amd-4.6.1"), isManaged: true));

        string a = _paths.GetInstallationConfigDirectory(Path.Combine(_tempDir, "one", "larp"), isManaged: false);
        string b = _paths.GetInstallationConfigDirectory(Path.Combine(_tempDir, "two", "larp"), isManaged: false);
        Assert.StartsWith(Path.Combine(_paths.ConfigRootDirectory, "local", "larp-"), a, StringComparison.Ordinal);
        Assert.NotEqual(a, b);
        Assert.Equal(a, _paths.GetInstallationConfigDirectory(Path.Combine(_tempDir, "one", "larp") + Path.DirectorySeparatorChar, isManaged: false));
    }

    [Fact]
    public void TakingBack_OnlyWhenTheFileChanged()
    {
        Assert.False(RuntimeConfigIsolation.NeedsTakingBack("AA", "aa"));
        Assert.False(RuntimeConfigIsolation.NeedsTakingBack("AA", null));
        Assert.True(RuntimeConfigIsolation.NeedsTakingBack("AA", "BB"));
        Assert.True(RuntimeConfigIsolation.NeedsTakingBack(null, "BB"));
        Assert.Null(RuntimeConfigIsolation.DeserializeOwner("not json"));
        RuntimeConfigOwner owner = new("x", "c", new Dictionary<string, string?> { ["a"] = null });
        Assert.Equal("x", RuntimeConfigIsolation.DeserializeOwner(RuntimeConfigIsolation.Serialize(owner))!.InstallationId);
    }

    [Fact]
    public async Task FirstTime_TheSharedFilesBecomeTheInstallationsOwn_AndAreKeptAsTheyWere()
    {
        await File.WriteAllTextAsync(SharedSettings, "[picture]\nframe_rate = 60\n");
        await File.WriteAllTextAsync(Path.Combine(_paths.DataDirectory, "options.ini"), "gpu_debug = on\n");
        LocalLarpInstallation amd = Managed("larp-amd", "amd-4.7");

        Assert.True((await _store.EnsureAsync(amd)).IsSuccess);

        string config = _store.GetConfigDirectory(amd);
        Assert.Contains("frame_rate = 60", await File.ReadAllTextAsync(Path.Combine(config, RuntimeOptionFiles.SettingsRelativePath)), StringComparison.Ordinal);
        Assert.Contains("gpu_debug = on", await File.ReadAllTextAsync(Path.Combine(config, "options.ini")), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_paths.ConfigBeforeIsolationDirectory, RuntimeOptionFiles.SettingsRelativePath)));
        Assert.True(File.Exists(Path.Combine(_paths.DataDirectory, RuntimeConfigIsolation.OwnerFileName)));
    }

    [Fact]
    public async Task EachRuntime_PlaysWithItsOwnSettings_AndTheGamesChangesGoBackToIt()
    {
        await File.WriteAllTextAsync(SharedSettings, "[picture]\nframe_rate = 60\n");
        LocalLarpInstallation amd = Managed("larp-amd", "amd-4.7");
        LocalLarpInstallation city = Managed("larpcity", "v1.3.0", channel: "windows-amd");

        Assert.True((await _store.SwapInAsync(amd)).IsSuccess);
        await File.WriteAllTextAsync(SharedSettings, "[picture]\nframe_rate = 120\n"); // F10 during the session
        Assert.True((await _store.SwapOutAsync()).IsSuccess);
        Assert.Contains("frame_rate = 120", await File.ReadAllTextAsync(Path.Combine(_store.GetConfigDirectory(amd), RuntimeOptionFiles.SettingsRelativePath)), StringComparison.Ordinal);

        // Another runtime never sees larp-amd's file: it starts from its own defaults and keeps what its game writes.
        Assert.True((await _store.SwapInAsync(city)).IsSuccess);
        Assert.False(File.Exists(SharedSettings));
        await File.WriteAllTextAsync(SharedSettings, "[f10]\nupscaler = dlss\n");
        Assert.True((await _store.SwapOutAsync()).IsSuccess);

        Assert.True((await _store.SwapInAsync(amd)).IsSuccess);
        Assert.Contains("frame_rate = 120", await File.ReadAllTextAsync(SharedSettings), StringComparison.Ordinal);
        Assert.Contains("upscaler = dlss", await File.ReadAllTextAsync(Path.Combine(_store.GetConfigDirectory(city), RuntimeOptionFiles.SettingsRelativePath)), StringComparison.Ordinal);
        Assert.DoesNotContain("upscaler", await File.ReadAllTextAsync(Path.Combine(_store.GetConfigDirectory(amd), RuntimeOptionFiles.SettingsRelativePath)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANewVersion_StartsFromItsRuntimesLatest_NeverFromAnotherRuntime()
    {
        LocalLarpInstallation old = Managed("larp-amd", "amd-4.6.1");
        LocalLarpInstallation city = Managed("larpcity", "v1.3.0");
        Assert.True((await _store.EnsureAsync(old)).IsSuccess);
        Assert.True((await _store.EnsureAsync(city)).IsSuccess);
        await WriteAsync(Path.Combine(_store.GetConfigDirectory(old), RuntimeOptionFiles.SettingsRelativePath), "[picture]\nframe_rate = 90\n");
        await WriteAsync(Path.Combine(_store.GetConfigDirectory(old), "options.ini"), "pipeline_wait = 4\n");
        await WriteAsync(Path.Combine(_store.GetConfigDirectory(city), RuntimeOptionFiles.SettingsRelativePath), "[f10]\nlarpcity = yes\n");
        File.SetLastWriteTimeUtc(Path.Combine(_store.GetConfigDirectory(city), RuntimeOptionFiles.SettingsRelativePath), DateTime.UtcNow.AddMinutes(5));

        LocalLarpInstallation next = Managed("larp-amd", "amd-4.7");
        Assert.True((await _store.EnsureAsync(next)).IsSuccess);

        string config = _store.GetConfigDirectory(next);
        Assert.Contains("frame_rate = 90", await File.ReadAllTextAsync(Path.Combine(config, RuntimeOptionFiles.SettingsRelativePath)), StringComparison.Ordinal);
        Assert.Contains("pipeline_wait = 4", await File.ReadAllTextAsync(Path.Combine(config, "options.ini")), StringComparison.Ordinal);

        // From here on each version keeps its own copy.
        await WriteAsync(Path.Combine(config, RuntimeOptionFiles.SettingsRelativePath), "[picture]\nframe_rate = 30\n");
        Assert.Contains("frame_rate = 90", await File.ReadAllTextAsync(Path.Combine(_store.GetConfigDirectory(old), RuntimeOptionFiles.SettingsRelativePath)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASessionThatNeverGaveItsFileBack_IsTakenBackBeforeTheNext_AndAnEditInLlIsNotOverwritten()
    {
        LocalLarpInstallation amd = Managed("larp-amd", "amd-4.7");
        LocalLarpInstallation city = Managed("larpcity", "v1.3.0");
        await _store.EnsureAsync(amd);
        await WriteAsync(Path.Combine(_store.GetConfigDirectory(amd), RuntimeOptionFiles.SettingsRelativePath), "[picture]\nframe_rate = 60\n");

        Assert.True((await _store.SwapInAsync(amd)).IsSuccess);
        await File.WriteAllTextAsync(SharedSettings, "[picture]\nframe_rate = 144\n"); // LL closed while the game ran

        Assert.True((await _store.SwapInAsync(city)).IsSuccess);
        string amdSettings = Path.Combine(_store.GetConfigDirectory(amd), RuntimeOptionFiles.SettingsRelativePath);
        Assert.Contains("frame_rate = 144", await File.ReadAllTextAsync(amdSettings), StringComparison.Ordinal);
        Assert.True((await _store.SwapOutAsync()).IsSuccess);

        // After its session, an edit made on the options page wins over the unchanged file left in data/.
        Assert.True((await _store.SwapInAsync(amd)).IsSuccess);
        Assert.True((await _store.SwapOutAsync()).IsSuccess);
        await File.WriteAllTextAsync(amdSettings, "[picture]\nframe_rate = 30\n");
        Assert.True((await _store.SwapInAsync(amd)).IsSuccess);
        Assert.Contains("frame_rate = 30", await File.ReadAllTextAsync(SharedSettings), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALocalFolder_KeepsItsOwnOptionsIni_ButGetsItsOwnTitleFiles()
    {
        string root = Path.Combine(_tempDir, "mine", "larp");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "options.ini"), "gpu_debug = on\n");
        LocalLarpInstallation local = new("external:mine", "mine", root, Path.Combine(root, "bin", "larp.exe"), _paths.DataDirectory, Path.Combine(root, "options.ini"), IsManaged: false);
        await File.WriteAllTextAsync(SharedSettings, "[picture]\nframe_rate = 60\n");

        Assert.True((await _store.SwapInAsync(local)).IsSuccess);

        string config = _store.GetConfigDirectory(local);
        Assert.StartsWith(Path.Combine(_paths.ConfigRootDirectory, "local"), config, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(config, "options.ini")));
        Assert.True(File.Exists(Path.Combine(config, RuntimeOptionFiles.SettingsRelativePath)));
    }

    private LocalLarpInstallation Managed(string runtime, string tag, string? channel = null)
    {
        string root = channel is null
            ? Path.Combine(_paths.RuntimesRootDirectory, runtime, tag)
            : Path.Combine(_paths.RuntimesRootDirectory, runtime, channel, tag);
        string id = channel is null ? $"{runtime}/{tag}" : $"{runtime}/{channel}/{tag}";
        string options = Path.Combine(_paths.GetInstallationConfigDirectory(root, isManaged: true), "options.ini");
        return new LocalLarpInstallation(id, tag, root, Path.Combine(root, "bin", "larp.exe"), _paths.DataDirectory, options, IsManaged: true, RuntimeId: runtime, ChannelId: channel);
    }

    private static async Task WriteAsync(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, text);
    }
}
