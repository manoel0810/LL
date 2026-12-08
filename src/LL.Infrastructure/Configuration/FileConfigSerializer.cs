using System.Text;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;

namespace LL.Infrastructure.Configuration;

/// <summary>
/// Persists INI documents to disk atomically while preserving user comments and unknown keys.
/// </summary>
public sealed class FileConfigSerializer : IConfigSerializer
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public async Task<Result<IniDocument>> LoadAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return Result<IniDocument>.Failure("config.invalid_path", "File path cannot be empty.");
        }

        if (!File.Exists(filePath))
        {
            return Result<IniDocument>.Success(IniDocument.Empty());
        }

        try
        {
            string content = await File.ReadAllTextAsync(filePath, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            return IniParser.Parse(content);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result<IniDocument>.Failure("config.read_failed", ex.Message);
        }
    }

    public async Task<Result> SaveAsync(string filePath, IniDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        if (string.IsNullOrWhiteSpace(filePath))
        {
            return Result.Failure("config.invalid_path", "File path cannot be empty.");
        }

        try
        {
            string? directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string serialized = IniParser.Serialize(document);
            string tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";

            await File.WriteAllTextAsync(tempPath, serialized, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, filePath, overwrite: true);

            return Result.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result.Failure("config.write_failed", ex.Message);
        }
    }
}
