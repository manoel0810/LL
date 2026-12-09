using LL.App.Services;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Runtimes;
using LL.Core.Updates;
using LL.Infrastructure.Configuration;
using LL.Infrastructure.System;
using NSubstitute;
using Xunit;

namespace LL.Tests.Runtimes;

public sealed class MultiRuntimeSettingsTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ll-multiruntime-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void ResolveProfile_FallsBackToLegacyProfileAndWithProfileKeepsDefaultRuntimeInProfile()
    {
        LaunchProfile legacy = LaunchProfile.Default with { StreamBudgetMb = 3072 };
        LaunchProfile city = LaunchProfile.Default with { Console = ConsoleProfile.SeriesS };
        UserSettings settings = UserSettings.Default with { Profile = legacy };

        Assert.Same(legacy, settings.ResolveProfile(RuntimeIds.LarpCity));

        UserSettings updated = settings.WithProfile(RuntimeIds.LarpCity, city).WithProfile("LARP-AMD", legacy with { HdrEnabled = true });
        Assert.Same(city, updated.ResolveProfile(RuntimeIds.LarpCity));
        Assert.True(updated.Profile.HdrEnabled);
        Assert.False(updated.ProfilesByRuntime.ContainsKey(RuntimeIds.LarpAmd));
        Assert.Empty(settings.ProfilesByRuntime);
    }

    [Fact]
    public async Task JsonStore_LegacyFileMigratesAndNewFieldsRoundTrip()
    {
        WorkspacePaths paths = new(_tempDir, _tempDir);
        Directory.CreateDirectory(_tempDir);
        await File.WriteAllTextAsync(paths.UserSettingsFilePath, """
            { "Theme": "Light", "Profile": { "Console": "SeriesS", "StreamBudgetMb": 2048 } }
            """);
        JsonUserSettingsStore store = new(paths);

        UserSettings legacy = (await store.LoadAsync()).Value;
        Assert.Equal(RuntimeIds.LarpAmd, legacy.PreferredRuntimeId);
        Assert.Empty(legacy.ProfilesByRuntime);
        Assert.Equal(ConsoleProfile.SeriesS, legacy.ResolveProfile(RuntimeIds.LarpAmd).Console);

        UserSettings multi = legacy.WithProfile(RuntimeIds.LarpCity, LaunchProfile.Default with { HdrEnabled = true }) with
        {
            PreferredRuntimeId = RuntimeIds.LarpCity,
            PreferredChannelByRuntime = new Dictionary<string, string> { [RuntimeIds.LarpCity] = "windows-amd" },
            IncludePrereleasesByRuntime = new Dictionary<string, bool> { [RuntimeIds.LarpCity] = true }
        };
        Assert.True((await store.SaveAsync(multi)).IsSuccess);

        UserSettings reloaded = (await store.LoadAsync()).Value;
        Assert.Equal(RuntimeIds.LarpCity, reloaded.PreferredRuntimeId);
        Assert.Equal("windows-amd", reloaded.PreferredChannelByRuntime[RuntimeIds.LarpCity]);
        Assert.True(reloaded.IncludePrereleasesByRuntime[RuntimeIds.LarpCity]);
        Assert.True(reloaded.ResolveProfile(RuntimeIds.LarpCity).HdrEnabled);
        Assert.Equal(2048, reloaded.Profile.StreamBudgetMb);
    }

    [Fact]
    public async Task LauncherStateStore_SavingKeepsRuntimePreferencesItDoesNotEdit()
    {
        UserSettings onDisk = UserSettings.Default.WithProfile(RuntimeIds.LarpCity, LaunchProfile.Default with { HdrEnabled = true }) with
        {
            PreferredRuntimeId = RuntimeIds.LarpCity
        };
        IUserSettingsStore store = Substitute.For<IUserSettingsStore>();
        store.LoadAsync(Arg.Any<CancellationToken>()).Returns(Result<UserSettings>.Success(onDisk));
        UserSettings? saved = null;
        store.SaveAsync(Arg.Do<UserSettings>(s => saved = s), Arg.Any<CancellationToken>()).Returns(Result.Success());

        LauncherStateStore state = new(Substitute.For<IConfigSerializer>(), store, new WorkspacePaths(_tempDir, _tempDir));
        await state.LoadUserSettingsAsync();
        state.UpdateSidebarCollapsed(true, persist: false);
        Assert.True((await state.SaveUserSettingsAsync()).IsSuccess);

        Assert.NotNull(saved);
        Assert.True(saved.SidebarCollapsed);
        Assert.Equal(RuntimeIds.LarpCity, saved.PreferredRuntimeId);
        Assert.True(saved.ResolveProfile(RuntimeIds.LarpCity).HdrEnabled);
    }

    [Fact]
    public void LegacyModels_DefaultToLarpAmdFullInstall()
    {
        LocalLarpInstallation install = new("id", "name", "root", "exe", "data", "options.ini", true);
        LarpReleaseInfo release = new("amd-4.6.1", "t", DateTimeOffset.UtcNow, string.Empty, []);

        Assert.Equal(RuntimeIds.LarpAmd, install.RuntimeId);
        Assert.Null(install.ChannelId);
        Assert.Equal(RuntimeInstallMode.Full, install.InstallMode);
        Assert.Equal(RuntimeIds.LarpAmd, release.RuntimeId);
    }
}
