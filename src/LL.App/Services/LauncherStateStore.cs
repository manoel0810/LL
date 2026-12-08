using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Diagnostics;
using LL.Core.Hardware;
using LL.Core.Updates;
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
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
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
    private LocalLarpInstallation? _activeInstallation;

    [ObservableProperty]
    private AppThemePreference _themePreference = AppThemePreference.Dark;

    [ObservableProperty]
    private string _compatibilityWrapperPath = string.Empty;

    [ObservableProperty]
    private CrashAdvice? _lastCrashAdvice;

    public IReadOnlyList<GameLibraryEntry> GameLibrary { get; private set; } = [];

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

    public async Task ApplyInstallationAsync(
        LocalLarpInstallation? installation,
        CancellationToken cancellationToken = default)
    {
        ActiveInstallation = installation;
        ActiveRuntimeTag = installation?.Id;

        if (installation is not null)
        {
            if (string.IsNullOrWhiteSpace(GameExecutablePath) &&
                !string.IsNullOrWhiteSpace(installation.DetectedGameDirectory))
            {
                GameExecutablePath = installation.DetectedGameDirectory;
            }

            LaunchProfile hydrated = Profile;
            if (installation.DetectedConsoleProfile is { } detectedConsole)
            {
                hydrated = hydrated with { Console = detectedConsole };
            }

            if (File.Exists(installation.OptionsIniPath))
            {
                Result<IniDocument> iniRes = await _configSerializer
                    .LoadAsync(installation.OptionsIniPath, cancellationToken)
                    .ConfigureAwait(false);
                if (iniRes.IsSuccess)
                {
                    hydrated = LarpConfigMapper.ApplyIniOverrides(hydrated, iniRes.Value);
                }
            }

            Profile = hydrated;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task LoadLibraryAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_paths.LibraryFilePath))
        {
            GameLibrary = [];
            return;
        }

        try
        {
            string json = await File.ReadAllTextAsync(_paths.LibraryFilePath, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            GameLibrary = JsonSerializer.Deserialize<List<GameLibraryEntry>>(json) ?? [];
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            GameLibrary = [];
        }
    }

    public async Task AddOrUpdateLibraryEntryAsync(GameLibraryEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        List<GameLibraryEntry> updated = [.. GameLibrary];
        int existingIndex = updated.FindIndex(e => string.Equals(e.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
        if (existingIndex >= 0)
        {
            updated[existingIndex] = entry;
        }
        else
        {
            updated.Insert(0, entry);
        }

        GameLibrary = updated;
        Directory.CreateDirectory(_paths.WorkspaceDirectory);
        string json = JsonSerializer.Serialize(updated, new JsonSerializerOptions { WriteIndented = true });
        string tempPath = $"{_paths.LibraryFilePath}.{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(tempPath, json, Utf8NoBom, cancellationToken).ConfigureAwait(false);
        File.Move(tempPath, _paths.LibraryFilePath, overwrite: true);

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<Result> SaveOptionsIniAsync(CancellationToken cancellationToken = default)
    {
        string optionsPath = ActiveInstallation?.OptionsIniPath ?? Path.Combine(_paths.DataDirectory, "options.ini");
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
