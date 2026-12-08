namespace LL.Core.Security;

/// <summary>Authenticity of the title executable that LL hands to <c>larp.exe</c>.</summary>
public enum TitleIntegrityStatus
{
    /// <summary>Not checked yet (no path, or the check is still running).</summary>
    NotChecked = 0,

    /// <summary>SHA-256 matches the one executable LL knows to be authentic.</summary>
    Verified = 1,

    /// <summary>SHA-256 differs from every known digest: the file comes from an unknown source.</summary>
    UnknownSource = 2,

    /// <summary>The file does not exist or could not be read.</summary>
    Unreadable = 3
}

/// <summary>Result of hashing the title executable.</summary>
public sealed record TitleIntegrityReport(
    string ExecutablePath,
    TitleIntegrityStatus Status,
    string? ActualSha256,
    bool IsTrustedByUser = false)
{
    /// <summary>True when launching must first ask the user whether they trust the file.</summary>
    public bool RequiresTrustConfirmation => Status == TitleIntegrityStatus.UnknownSource && !IsTrustedByUser;
}

/// <summary>
/// The only title executable whose authenticity LL knows. Any other digest is treated as an unknown source:
/// LL cannot tell whether it is safe, so the user decides whether to trust it.
/// </summary>
public static class TitleExecutableIntegrity
{
    /// <summary>SHA-256 of the known-authentic <c>game_scarlett_master.exe</c>.</summary>
    public const string KnownSha256 = "e95020b2fa4a721db3df59fdecf75621730ac559d8835252f6c3b658d5a08993";

    /// <summary>Lower-case hex without spaces, or empty when the input is not a SHA-256 digest.</summary>
    public static string Normalize(string? sha256)
    {
        if (string.IsNullOrWhiteSpace(sha256))
        {
            return string.Empty;
        }

        string hex = sha256.Trim().Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        return hex.Length == 64 && hex.All(Uri.IsHexDigit) ? hex : string.Empty;
    }

    public static bool IsKnownAuthentic(string? sha256) =>
        string.Equals(Normalize(sha256), KnownSha256, StringComparison.Ordinal);

    /// <summary>Classifies a computed digest; <paramref name="trustedBySha256"/> holds digests the user chose to trust.</summary>
    public static TitleIntegrityReport Evaluate(
        string executablePath,
        string? actualSha256,
        IEnumerable<string>? trustedBySha256 = null)
    {
        string actual = Normalize(actualSha256);
        if (actual.Length == 0)
        {
            return new TitleIntegrityReport(executablePath, TitleIntegrityStatus.Unreadable, null);
        }

        if (IsKnownAuthentic(actual))
        {
            return new TitleIntegrityReport(executablePath, TitleIntegrityStatus.Verified, actual);
        }

        bool trusted = trustedBySha256?.Any(t => string.Equals(Normalize(t), actual, StringComparison.Ordinal)) ?? false;
        return new TitleIntegrityReport(executablePath, TitleIntegrityStatus.UnknownSource, actual, trusted);
    }
}
