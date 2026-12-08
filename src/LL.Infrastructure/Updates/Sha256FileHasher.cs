using LL.Core.Abstractions;
using LL.Core.Common;

namespace LL.Infrastructure.Updates;

/// <summary>Streams a file through SHA-256 without loading it into memory.</summary>
public sealed class Sha256FileHasher : IFileHasher
{
    public async Task<Result<string>> ComputeSha256Async(string filePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return Result<string>.Failure("hash.file_not_found", $"File '{filePath}' was not found.");
        }

        try
        {
            await using FileStream stream = new(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 1 << 20,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            string hex = await Sha256Verifier.ComputeHexAsync(stream, cancellationToken).ConfigureAwait(false);
            return Result<string>.Success(hex);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result<string>.Failure("hash.read_failed", ex.Message);
        }
    }
}
