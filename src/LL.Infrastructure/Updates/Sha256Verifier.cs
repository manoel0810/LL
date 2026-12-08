using System.Security.Cryptography;
using LL.Core.Common;

namespace LL.Infrastructure.Updates;

/// <summary>
/// Streaming SHA-256 hash computation and integrity verification.
/// </summary>
public static class Sha256Verifier
{
    public static async Task<string> ComputeHexAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    public static async Task<Result> VerifyFileAsync(
        string filePath,
        string expectedSha256Hex,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return Result.Failure("checksum.file_not_found", $"File '{filePath}' was not found for SHA-256 verification.");
        }

        if (string.IsNullOrWhiteSpace(expectedSha256Hex))
        {
            return Result.Failure("checksum.missing_expected", "Expected SHA-256 digest cannot be empty.");
        }

        string normalizedExpected = expectedSha256Hex.Trim().ToLowerInvariant();

        await using FileStream stream = File.OpenRead(filePath);
        string actual = await ComputeHexAsync(stream, cancellationToken).ConfigureAwait(false);

        if (!string.Equals(actual, normalizedExpected, StringComparison.Ordinal))
        {
            return Result.Failure(
                "update.checksum_mismatch",
                $"SHA-256 mismatch for '{Path.GetFileName(filePath)}': expected '{normalizedExpected}', got '{actual}'.");
        }

        return Result.Success();
    }
}
