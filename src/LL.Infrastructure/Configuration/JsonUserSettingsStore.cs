using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Infrastructure.System;

namespace LL.Infrastructure.Configuration;

/// <summary>
/// Persists <see cref="UserSettings"/> atomically as UTF-8 JSON inside the workspace directory.
/// </summary>
public sealed class JsonUserSettingsStore : IUserSettingsStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly WorkspacePaths _paths;

    public JsonUserSettingsStore(WorkspacePaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
    }

    public async Task<Result<UserSettings>> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_paths.UserSettingsFilePath))
        {
            return Result<UserSettings>.Success(UserSettings.Default);
        }

        try
        {
            string json = await File.ReadAllTextAsync(_paths.UserSettingsFilePath, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            UserSettings? settings = JsonSerializer.Deserialize<UserSettings>(json, JsonOptions);
            return Result<UserSettings>.Success(settings ?? UserSettings.Default);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result<UserSettings>.Failure("settings.read_failed", ex.Message);
        }
    }

    public async Task<Result> SaveAsync(UserSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        try
        {
            Directory.CreateDirectory(_paths.WorkspaceDirectory);
            string json = JsonSerializer.Serialize(settings, JsonOptions);
            string tempPath = $"{_paths.UserSettingsFilePath}.{Guid.NewGuid():N}.tmp";

            await File.WriteAllTextAsync(tempPath, json, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, _paths.UserSettingsFilePath, overwrite: true);

            return Result.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result.Failure("settings.write_failed", ex.Message);
        }
    }
}
