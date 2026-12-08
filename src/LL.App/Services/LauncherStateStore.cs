using CommunityToolkit.Mvvm.ComponentModel;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Diagnostics;
using LL.Core.Hardware;
using LL.Infrastructure.System;

namespace LL.App.Services;

public enum AppThemePreference
{
    System = 0,
    Dark = 1,
    Light = 2
}

/// <summary>
/// Central reactive state store shared across ViewModels during the desktop session.
/// </summary>
public sealed partial class LauncherStateStore : ObservableObject
{
    private readonly IConfigSerializer _configSerializer;
    private readonly WorkspacePaths _paths;

    public LauncherStateStore(IConfigSerializer configSerializer, WorkspacePaths paths)
    {
        ArgumentNullException.ThrowIfNull(configSerializer);
        ArgumentNullException.ThrowIfNull(paths);

        _configSerializer = configSerializer;
        _paths = paths;
    }

    [ObservableProperty]
    private LaunchProfile _profile = LaunchProfile.Default;

    [ObservableProperty]
    private HardwareProfile? _hardware;

    [ObservableProperty]
    private string _gameExecutablePath = string.Empty;

    [ObservableProperty]
    private string? _activeRuntimeTag;

    [ObservableProperty]
    private AppThemePreference _themePreference = AppThemePreference.Dark;

    [ObservableProperty]
    private string _compatibilityWrapperPath = string.Empty;

    [ObservableProperty]
    private CrashAdvice? _lastCrashAdvice;

    public event EventHandler? StateChanged;

    public void UpdateProfile(LaunchProfile updated)
    {
        ArgumentNullException.ThrowIfNull(updated);
        Profile = updated;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateHardware(HardwareProfile hardware)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        Hardware = hardware;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateGameExecutablePath(string path)
    {
        GameExecutablePath = path ?? string.Empty;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateActiveRuntimeTag(string? tag)
    {
        ActiveRuntimeTag = tag;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateLastCrashAdvice(CrashAdvice? advice)
    {
        LastCrashAdvice = advice;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<Result> SaveOptionsIniAsync(CancellationToken cancellationToken = default)
    {
        string optionsPath = Path.Combine(_paths.DataDirectory, "options.ini");
        Result<IniDocument> loaded = await _configSerializer.LoadAsync(optionsPath, cancellationToken).ConfigureAwait(false);
        IniDocument doc = loaded.IsSuccess ? loaded.Value : IniDocument.Empty();

        Result<LarpInvocationPlan> planResult = LarpConfigMapper.BuildInvocationPlan(Profile, string.IsNullOrWhiteSpace(GameExecutablePath) ? "game.exe" : GameExecutablePath);
        if (planResult.IsFailure)
        {
            return Result.Failure(planResult.Error!);
        }

        foreach (KeyValuePair<string, string> kvp in planResult.Value.OptionsIniValues)
        {
            doc.SetValue(kvp.Key, kvp.Value);
        }

        return await _configSerializer.SaveAsync(optionsPath, doc, cancellationToken).ConfigureAwait(false);
    }
}
