using System.Text;
using System.Text.Json;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Infrastructure.System;

namespace LL.Infrastructure.Updates;

/// <summary>
/// Manages versioned <c>runtimes/larp/&lt;tag&gt;/</c> installations while keeping <c>data/</c> isolated for non-destructive updates and 1-click rollback.
/// </summary>
public sealed class LarpRuntimeManager : ILarpRuntimeManager
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly WorkspacePaths _paths;

    public LarpRuntimeManager(WorkspacePaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
    }

    public Task<Result<IReadOnlyList<string>>> GetInstalledTagsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Directory.Exists(_paths.RuntimesDirectory))
        {
            return Task.FromResult(Result<IReadOnlyList<string>>.Success([]));
        }

        string[] tags = Directory.GetDirectories(_paths.RuntimesDirectory)
            .Select(static dir => Path.GetFileName(dir)!)
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .OrderByDescending(static name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return Task.FromResult(Result<IReadOnlyList<string>>.Success(tags));
    }

    public async Task<Result<string?>> GetActiveTagAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_paths.ActiveRuntimeFilePath))
        {
            return Result<string?>.Success(null);
        }

        try
        {
            string json = await File.ReadAllTextAsync(_paths.ActiveRuntimeFilePath, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(json);

            if (doc.RootElement.TryGetProperty("activeTag", out JsonElement tagEl) &&
                tagEl.ValueKind == JsonValueKind.String)
            {
                string? tag = tagEl.GetString();
                if (!string.IsNullOrWhiteSpace(tag) && Directory.Exists(_paths.GetRuntimeDirectory(tag)))
                {
                    return Result<string?>.Success(tag);
                }
            }

            return Result<string?>.Success(null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result<string?>.Failure("runtime.state_read_failed", ex.Message);
        }
    }

    public async Task<Result> ActivateTagAsync(string tagName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tagName))
        {
            return Result.Failure("runtime.invalid_tag", "Runtime tag name cannot be empty.");
        }

        string runtimeDir = _paths.GetRuntimeDirectory(tagName);
        if (!Directory.Exists(runtimeDir))
        {
            return Result.Failure("runtime.not_installed", $"Runtime tag '{tagName}' is not installed.");
        }

        try
        {
            Directory.CreateDirectory(_paths.WorkspaceDirectory);
            Directory.CreateDirectory(_paths.DataDirectory);

            string payload = JsonSerializer.Serialize(new { activeTag = tagName, updatedAtUtc = DateTimeOffset.UtcNow });
            string tempPath = $"{_paths.ActiveRuntimeFilePath}.{Guid.NewGuid():N}.tmp";

            await File.WriteAllTextAsync(tempPath, payload, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, _paths.ActiveRuntimeFilePath, overwrite: true);

            return Result.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result.Failure("runtime.activate_failed", ex.Message);
        }
    }

    public string? ResolveExecutablePath(string tagName)
    {
        string runtimeDir = _paths.GetRuntimeDirectory(tagName);
        if (!Directory.Exists(runtimeDir))
        {
            return null;
        }

        string binCandidate = Path.Combine(runtimeDir, "bin", "larp.exe");
        if (File.Exists(binCandidate))
        {
            return binCandidate;
        }

        string rootCandidate = Path.Combine(runtimeDir, "larp.exe");
        if (File.Exists(rootCandidate))
        {
            return rootCandidate;
        }

        return Directory.EnumerateFiles(runtimeDir, "larp.exe", SearchOption.AllDirectories).FirstOrDefault();
    }
}
