using System.Text;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Runtimes;
using LL.Core.Updates;

namespace LL.Infrastructure.Runtimes;

/// <summary>
/// File side of <see cref="IRuntimeOptionsStore"/>. Everything is the installation's own (see
/// <see cref="RuntimeConfigIsolation"/>): <c>settings.ini</c> and <c>title-values.ini</c> in its configuration folder
/// (put beside the saves only while it runs), and <c>controls.ini</c> and <c>launcher.ini</c> beside its
/// <c>options.ini</c> (its configuration folder for a downloaded runtime, the folder itself for a local one, where the
/// runtime's own launcher keeps them).
/// </summary>
public sealed class RuntimeOptionsStore : IRuntimeOptionsStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly IRuntimeConfigStore _configStore;

    public RuntimeOptionsStore(IRuntimeConfigStore configStore)
    {
        ArgumentNullException.ThrowIfNull(configStore);
        _configStore = configStore;
    }

    public async Task<Result<RuntimeOptionsSnapshot?>> LoadAsync(LocalLarpInstallation installation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(installation);

        try
        {
            string? manifestPath = ManifestPathOf(installation);
            if (manifestPath is null || !File.Exists(manifestPath))
            {
                return Result<RuntimeOptionsSnapshot?>.Success(null);
            }

            Result<RuntimeOptionsManifest> manifest = RuntimeOptionsManifestParser.Parse(
                await File.ReadAllTextAsync(manifestPath, cancellationToken).ConfigureAwait(false));
            if (manifest.IsFailure)
            {
                return Result<RuntimeOptionsSnapshot?>.Failure(manifest.Error!);
            }

            Result ensured = await _configStore.EnsureAsync(installation, cancellationToken).ConfigureAwait(false);
            if (ensured.IsFailure)
            {
                return Result<RuntimeOptionsSnapshot?>.Failure(ensured.Error!);
            }

            Paths paths = PathsOf(installation);
            IniDocument? options = await ReadIniAsync(paths.Options, cancellationToken).ConfigureAwait(false);
            RuntimeOptionFileSet files = new(
                RuntimeOptionFiles.Flatten(await ReadIniAsync(paths.Settings, cancellationToken).ConfigureAwait(false)),
                RuntimeOptionFiles.Flatten(options),
                RuntimeOptionFiles.Flatten(await ReadIniAsync(paths.Controls, cancellationToken).ConfigureAwait(false)),
                RuntimeOptionFiles.ReadLauncher(await ReadTextAsync(paths.Launcher, cancellationToken).ConfigureAwait(false)));

            string binDirectory = Path.GetDirectoryName(manifestPath) ?? installation.RootPath;
            return Result<RuntimeOptionsSnapshot?>.Success(new RuntimeOptionsSnapshot(
                manifest.Value,
                RuntimeOptionRules.ReadValues(manifest.Value, files),
                RuntimeOptionFiles.Flatten(await ReadIniAsync(paths.GameValues, cancellationToken).ConfigureAwait(false)),
                LarpOptionsEnvironmentMapper.Build(options, binDirectory, xessAvailable: false).Variables));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result<RuntimeOptionsSnapshot?>.Failure("runtime_options.read_failed", ex.Message);
        }
    }

    public async Task<Result> SaveAsync(LocalLarpInstallation installation, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(installation);
        ArgumentNullException.ThrowIfNull(changes);

        Dictionary<RuntimeOptionSource, Dictionary<string, string>> bySource = [];
        foreach ((string id, string value) in changes)
        {
            if (ParseId(id) is not { } parsed || value.Any(static c => char.IsControl(c) || c is ';' or '#'))
            {
                return Result.Failure("runtime_options.invalid_value", $"'{value}' cannot be written for {id}.");
            }

            if (!bySource.TryGetValue(parsed.Source, out Dictionary<string, string>? group))
            {
                bySource[parsed.Source] = group = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            group[parsed.Key] = value.Trim();
        }

        Result ensured = await _configStore.EnsureAsync(installation, cancellationToken).ConfigureAwait(false);
        if (ensured.IsFailure)
        {
            return ensured;
        }

        Paths paths = PathsOf(installation);
        try
        {
            foreach ((RuntimeOptionSource source, Dictionary<string, string> values) in bySource)
            {
                if (source == RuntimeOptionSource.Launcher)
                {
                    string text = RuntimeOptionFiles.WriteLauncher(await ReadTextAsync(paths.Launcher, cancellationToken).ConfigureAwait(false), values);
                    await WriteAtomicAsync(paths.Launcher, text, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                string path = source switch
                {
                    RuntimeOptionSource.Settings => paths.Settings,
                    RuntimeOptionSource.Controls => paths.Controls,
                    _ => paths.Options
                };
                IniDocument document = await ReadIniAsync(path, cancellationToken).ConfigureAwait(false) ?? IniDocument.Empty();
                foreach ((string key, string value) in values)
                {
                    RuntimeOptionFiles.Set(document, key, value, source == RuntimeOptionSource.Settings ? RuntimeOptionFiles.SettingsSection : null);
                }

                await WriteAtomicAsync(path, IniParser.Serialize(document), cancellationToken).ConfigureAwait(false);
            }

            return Result.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Failure("runtime_options.write_failed", ex.Message);
        }
    }

    /// <summary><c>launcher-options.json</c> beside the installation's executable.</summary>
    public static string? ManifestPathOf(LocalLarpInstallation installation)
    {
        ArgumentNullException.ThrowIfNull(installation);
        string? bin = Path.GetDirectoryName(installation.ExecutablePath);
        return string.IsNullOrWhiteSpace(bin) ? null : Path.Combine(bin, RuntimeOptionsManifest.FileName);
    }

    /// <summary><c>controls.ini</c> and <c>launcher.ini</c> sit beside <c>options.ini</c>.</summary>
    public static string ControlsPathOf(string optionsIniPath) =>
        Path.Combine(Path.GetDirectoryName(optionsIniPath) ?? string.Empty, RuntimeOptionFiles.ControlsFileName);

    public static string LauncherPathOf(string optionsIniPath) =>
        Path.Combine(Path.GetDirectoryName(optionsIniPath) ?? string.Empty, RuntimeOptionFiles.LauncherFileName);

    /// <summary>The title files are the installation's own copies (put beside the saves only while it runs).</summary>
    private Paths PathsOf(LocalLarpInstallation installation) => new(
        Path.Combine(_configStore.GetConfigDirectory(installation), RuntimeOptionFiles.SettingsRelativePath),
        Path.Combine(_configStore.GetConfigDirectory(installation), RuntimeOptionFiles.GameValuesRelativePath),
        installation.OptionsIniPath,
        ControlsPathOf(installation.OptionsIniPath),
        LauncherPathOf(installation.OptionsIniPath));

    private static (RuntimeOptionSource Source, string Key)? ParseId(string id)
    {
        int colon = id.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
        {
            return null;
        }

        RuntimeOptionSource? source = id[..colon] switch
        {
            "settings" => RuntimeOptionSource.Settings,
            "options" => RuntimeOptionSource.Options,
            "controls" => RuntimeOptionSource.Controls,
            "launcher" => RuntimeOptionSource.Launcher,
            _ => null
        };
        string key = id[(colon + 1)..];
        return source is not null && key.Length is > 0 and <= 64 && key.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_')
            ? (source.Value, key)
            : null;
    }

    private static async Task<string?> ReadTextAsync(string path, CancellationToken cancellationToken) =>
        File.Exists(path) ? await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false) : null;

    private static async Task<IniDocument?> ReadIniAsync(string path, CancellationToken cancellationToken)
    {
        string? text = await ReadTextAsync(path, cancellationToken).ConfigureAwait(false);
        if (text is null)
        {
            return null;
        }

        Result<IniDocument> parsed = IniParser.Parse(text.TrimStart('﻿'));
        return parsed.IsSuccess ? parsed.Value : null;
    }

    private static async Task WriteAtomicAsync(string path, string content, CancellationToken cancellationToken)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
        }

        string temp = $"{path}.{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(temp, content, Utf8NoBom, cancellationToken).ConfigureAwait(false);
        File.Move(temp, path, overwrite: true);
    }

    private sealed record Paths(string Settings, string GameValues, string Options, string Controls, string Launcher);
}
