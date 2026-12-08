using System.Text.RegularExpressions;

namespace LL.Core.Diagnostics;

/// <summary>Helpers for showing raw console output (larp's tracing logs) as plain text.</summary>
public static partial class ConsoleText
{
    /// <summary>Removes ANSI/VT100 escape sequences (colours, cursor moves) and trailing whitespace.</summary>
    public static string StripAnsi(string? line) =>
        string.IsNullOrEmpty(line) ? string.Empty : AnsiEscapeRegex().Replace(line, string.Empty).TrimEnd();

    [GeneratedRegex(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-Z\\-_])", RegexOptions.CultureInvariant)]
    private static partial Regex AnsiEscapeRegex();
}
