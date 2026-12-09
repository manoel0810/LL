using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace LL.Core.Runtimes;

/// <summary>
/// Compiles and evaluates catalog regexes. Patterns can come from user-supplied catalog files, so every one is
/// case-insensitive, culture-invariant and bounded by a match timeout (a slow pattern counts as "no match").
/// </summary>
public static class RuntimePatterns
{
    public static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(250);

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly ConcurrentDictionary<string, Regex> Cache = new(StringComparer.Ordinal);

    /// <summary>Returns <see langword="null"/> when the pattern is valid, otherwise the parser's error message.</summary>
    public static string? Validate(string pattern)
    {
        try
        {
            _ = new Regex(pattern, Options, MatchTimeout);
            return null;
        }
        catch (ArgumentException ex)
        {
            return ex.Message;
        }
    }

    public static bool IsMatch(string? pattern, string input, RegexOptions extra = RegexOptions.None) =>
        Match(pattern, input, extra) is { Success: true };

    public static Match? Match(string? pattern, string input, RegexOptions extra = RegexOptions.None)
    {
        if (string.IsNullOrEmpty(pattern))
        {
            return null;
        }

        try
        {
            return Get(pattern, extra).Match(input);
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    private static Regex Get(string pattern, RegexOptions extra) =>
        Cache.GetOrAdd(
            $"{(int)extra}:{pattern}",
            _ => new Regex(pattern, Options | extra, MatchTimeout));
}
