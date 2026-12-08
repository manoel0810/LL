using System.Text;
using LL.Core.Common;

namespace LL.Core.Configuration;

/// <summary>
/// Comment- and order-preserving in-memory representation of an INI document.
/// </summary>
public sealed class IniDocument
{
    private readonly List<IniLine> _lines;

    private IniDocument(List<IniLine> lines)
    {
        _lines = lines;
    }

    public static IniDocument Empty() => new([]);

    public static IniDocument FromLines(IEnumerable<IniLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return new IniDocument([.. lines]);
    }

    public IReadOnlyList<IniLine> Lines => _lines;

    public string? GetValue(string key, string? section = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        string? currentSection = null;
        foreach (IniLine line in _lines)
        {
            if (line.Kind == IniLineKind.Section)
            {
                currentSection = line.SectionName;
                continue;
            }

            if (line.Kind != IniLineKind.KeyValue)
            {
                continue;
            }

            if (SectionsMatch(currentSection, section) &&
                string.Equals(line.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return line.Value;
            }
        }

        return null;
    }

    public void SetValue(string key, string value, string? section = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);

        string? currentSection = null;
        int lastSectionLineIndex = -1;
        bool sectionFound = section is null;

        for (int i = 0; i < _lines.Count; i++)
        {
            IniLine line = _lines[i];
            if (line.Kind == IniLineKind.Section)
            {
                currentSection = line.SectionName;
                if (section is not null && string.Equals(currentSection, section, StringComparison.OrdinalIgnoreCase))
                {
                    sectionFound = true;
                    lastSectionLineIndex = i;
                }
                continue;
            }

            if (SectionsMatch(currentSection, section))
            {
                lastSectionLineIndex = i;
                if (line.Kind == IniLineKind.KeyValue &&
                    string.Equals(line.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    _lines[i] = line with { Value = value };
                    return;
                }
            }
        }

        IniLine newEntry = IniLine.CreateKeyValue(key, value);
        if (section is null)
        {
            // Insert root-level keys before the first explicit [section] so they stay global.
            int firstSectionIndex = _lines.FindIndex(static l => l.Kind == IniLineKind.Section);
            if (firstSectionIndex >= 0)
            {
                _lines.Insert(firstSectionIndex, newEntry);
            }
            else
            {
                _lines.Add(newEntry);
            }
            return;
        }

        if (!sectionFound)
        {
            if (_lines.Count > 0 && _lines[^1].Kind != IniLineKind.Blank)
            {
                _lines.Add(IniLine.CreateBlank());
            }
            _lines.Add(IniLine.CreateSection(section));
            _lines.Add(newEntry);
            return;
        }

        _lines.Insert(lastSectionLineIndex + 1, newEntry);
    }

    public bool RemoveKey(string key, string? section = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        string? currentSection = null;
        for (int i = 0; i < _lines.Count; i++)
        {
            IniLine line = _lines[i];
            if (line.Kind == IniLineKind.Section)
            {
                currentSection = line.SectionName;
                continue;
            }

            if (line.Kind == IniLineKind.KeyValue &&
                SectionsMatch(currentSection, section) &&
                string.Equals(line.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                _lines.RemoveAt(i);
                return true;
            }
        }

        return false;
    }

    public IReadOnlyDictionary<string, string> ToDictionary(string? section = null)
    {
        Dictionary<string, string> result = new(StringComparer.OrdinalIgnoreCase);
        string? currentSection = null;

        foreach (IniLine line in _lines)
        {
            if (line.Kind == IniLineKind.Section)
            {
                currentSection = line.SectionName;
                continue;
            }

            if (line.Kind == IniLineKind.KeyValue &&
                SectionsMatch(currentSection, section) &&
                line.Key is not null &&
                line.Value is not null)
            {
                result[line.Key] = line.Value;
            }
        }

        return result;
    }

    private static bool SectionsMatch(string? current, string? target) =>
        target is null
            ? current is null
            : string.Equals(current, target, StringComparison.OrdinalIgnoreCase);
}

public enum IniLineKind
{
    Blank = 0,
    Comment = 1,
    Section = 2,
    KeyValue = 3
}

public sealed record IniLine(
    IniLineKind Kind,
    string RawText,
    string? SectionName = null,
    string? Key = null,
    string? Value = null,
    string? InlineComment = null)
{
    public static IniLine CreateBlank() => new(IniLineKind.Blank, string.Empty);

    public static IniLine CreateComment(string rawText) => new(IniLineKind.Comment, rawText);

    public static IniLine CreateSection(string sectionName) => new(IniLineKind.Section, $"[{sectionName}]", SectionName: sectionName);

    public static IniLine CreateKeyValue(string key, string value, string? inlineComment = null) =>
        new(IniLineKind.KeyValue, $"{key} = {value}", Key: key, Value: value, InlineComment: inlineComment);
}

/// <summary>
/// Parses and serializes INI configuration files while preserving comments, blank lines, and unknown keys.
/// </summary>
public static class IniParser
{
    public static Result<IniDocument> Parse(string content)
    {
        if (content is null)
        {
            return Result<IniDocument>.Failure("ini.null_content", "INI content cannot be null.");
        }

        List<IniLine> lines = [];
        string[] rawLines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        for (int index = 0; index < rawLines.Length; index++)
        {
            string raw = rawLines[index];
            string trimmed = raw.Trim();

            if (trimmed.Length == 0)
            {
                lines.Add(IniLine.CreateBlank());
                continue;
            }

            if (trimmed.StartsWith(';') || trimmed.StartsWith('#'))
            {
                lines.Add(IniLine.CreateComment(raw));
                continue;
            }

            if (trimmed.StartsWith('['))
            {
                if (!trimmed.EndsWith(']') || trimmed.Length < 3)
                {
                    return Result<IniDocument>.Failure(
                        "ini.malformed_section",
                        $"Malformed section header at line {index + 1}: '{trimmed}'.");
                }

                string sectionName = trimmed[1..^1].Trim();
                lines.Add(IniLine.CreateSection(sectionName));
                continue;
            }

            int separatorIndex = trimmed.IndexOf('=');
            if (separatorIndex <= 0)
            {
                return Result<IniDocument>.Failure(
                    "ini.malformed_entry",
                    $"Expected 'key = value' at line {index + 1}: '{trimmed}'.");
            }

            string key = trimmed[..separatorIndex].Trim();
            string valuePart = trimmed[(separatorIndex + 1)..];
            (string value, string? inlineComment) = SplitInlineComment(valuePart);

            lines.Add(IniLine.CreateKeyValue(key, value, inlineComment));
        }

        return Result<IniDocument>.Success(IniDocument.FromLines(lines));
    }

    public static string Serialize(IniDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        StringBuilder builder = new();
        for (int i = 0; i < document.Lines.Count; i++)
        {
            IniLine line = document.Lines[i];
            string formatted = line.Kind switch
            {
                IniLineKind.Blank => string.Empty,
                IniLineKind.Comment => line.RawText,
                IniLineKind.Section => $"[{line.SectionName}]",
                IniLineKind.KeyValue => line.InlineComment is { Length: > 0 }
                    ? $"{line.Key} = {line.Value} {line.InlineComment}"
                    : $"{line.Key} = {line.Value}",
                _ => line.RawText
            };

            builder.Append(formatted);
            if (i < document.Lines.Count - 1)
            {
                builder.Append('\n');
            }
        }

        return builder.ToString();
    }

    private static (string Value, string? InlineComment) SplitInlineComment(string rawValuePart)
    {
        // Only treat ';' or '#' as an inline comment after a non-empty value token preceded by whitespace,
        // so standalone hex-like values such as '#FF0080' remain intact.
        bool sawValueChar = false;
        for (int i = 0; i < rawValuePart.Length; i++)
        {
            char current = rawValuePart[i];
            if (!char.IsWhiteSpace(current))
            {
                if (sawValueChar && (current == ';' || current == '#') && char.IsWhiteSpace(rawValuePart[i - 1]))
                {
                    string value = rawValuePart[..i].Trim();
                    string comment = rawValuePart[i..].TrimEnd();
                    return (value, comment);
                }

                sawValueChar = true;
            }
        }

        return (rawValuePart.Trim(), null);
    }
}
