using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Hardware;

namespace LL.Core.Runtimes;

/// <summary>Where a runtime reads one of the options its own launcher declares.</summary>
public enum RuntimeOptionSource
{
    /// <summary>The title's <c>settings.ini</c> in the data folder (also the in-game F10 menu).</summary>
    Settings,

    /// <summary><c>options.ini</c>, translated into <c>LARP_*</c> at each start.</summary>
    Options,

    /// <summary><c>controls.ini</c>: the mouse and keyboard keys.</summary>
    Controls,

    /// <summary><c>launcher.ini</c>: the start script's own switches, translated into <c>LARP_*</c>.</summary>
    Launcher
}

/// <summary>An option that only does something while another one has (or has not) one of the given values.</summary>
public sealed record RuntimeOptionDependency(string OptionId, IReadOnlyList<string> On, IReadOnlyList<string> Off, string? Why);

/// <summary>One option row of a runtime's <c>launcher-options.json</c>.</summary>
public sealed record RuntimeOptionRow(
    string Key,
    RuntimeOptionSource Source,
    string Label,
    string? About,
    IReadOnlyList<string> Choices,
    IReadOnlyDictionary<string, string> ChoiceNames,
    bool IsFreeText,
    bool NeedsRestart,
    string? Recommended,
    string? Default,
    GpuVendor? Card,
    IReadOnlyDictionary<string, GpuVendor> ChoiceCards,
    RuntimeOptionDependency? Needs,
    string? CustomPattern,
    string? Placeholder,
    bool IsSlider)
{
    /// <summary><c>source:key</c>, as the manifest's <c>needs.id</c> names an option.</summary>
    public string Id => RuntimeOptionsManifest.IdOf(Source, Key);
}

public sealed record RuntimeOptionGroup(string Name, IReadOnlyList<RuntimeOptionRow> Rows);

public sealed record RuntimeOptionTab(string Name, string Group, IReadOnlyList<RuntimeOptionGroup> Sections);

/// <summary>
/// The options a runtime's own launcher offers, read from the <c>launcher-options.json</c> it ships beside its
/// executable (larp-amd from 4.7 on). Any runtime that ships the file gets them in LL. Hidden tabs and rows marked
/// <c>soon</c> are left out, and so are rows of an unknown source.
/// </summary>
public sealed record RuntimeOptionsManifest(IReadOnlyList<RuntimeOptionTab> Tabs)
{
    public const string FileName = "launcher-options.json";

    public static string IdOf(RuntimeOptionSource source, string key) => $"{SourceName(source)}:{key}";

    public static string SourceName(RuntimeOptionSource source) => source switch
    {
        RuntimeOptionSource.Settings => "settings",
        RuntimeOptionSource.Controls => "controls",
        RuntimeOptionSource.Launcher => "launcher",
        _ => "options"
    };

    /// <summary>Each option once (the same option may sit on two tabs), in manifest order.</summary>
    public IReadOnlyList<RuntimeOptionRow> DistinctRows =>
        [.. Tabs.SelectMany(static t => t.Sections).SelectMany(static s => s.Rows).DistinctBy(static r => r.Id)];

    public bool Declares(RuntimeOptionSource source) => DistinctRows.Any(r => r.Source == source);
}

public static class RuntimeOptionsManifestParser
{
    public static Result<RuntimeOptionsManifest> Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        try
        {
            using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });

            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("tabs", out JsonElement tabsElement) ||
                tabsElement.ValueKind != JsonValueKind.Array)
            {
                return Invalid("there is no \"tabs\" list");
            }

            List<RuntimeOptionTab> tabs = [];
            foreach (JsonElement tab in tabsElement.EnumerateArray())
            {
                if (tab.ValueKind != JsonValueKind.Object || Bool(tab, "hidden"))
                {
                    continue;
                }

                List<RuntimeOptionGroup> sections = [];
                foreach (JsonElement section in Array(tab, "sections"))
                {
                    List<RuntimeOptionRow> rows = [.. Array(section, "rows").Select(ParseRow).OfType<RuntimeOptionRow>()];
                    if (rows.Count > 0)
                    {
                        sections.Add(new RuntimeOptionGroup(Text(section, "name") ?? string.Empty, rows));
                    }
                }

                if (sections.Count > 0)
                {
                    tabs.Add(new RuntimeOptionTab(Text(tab, "name") ?? string.Empty, Text(tab, "group") ?? string.Empty, sections));
                }
            }

            return tabs.Count == 0
                ? Invalid("no options are declared")
                : Result<RuntimeOptionsManifest>.Success(new RuntimeOptionsManifest(tabs));
        }
        catch (JsonException ex)
        {
            return Invalid($"invalid JSON: {ex.Message}");
        }
    }

    private static RuntimeOptionRow? ParseRow(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object || Bool(row, "soon") || Text(row, "k") is not { Length: > 0 } key)
        {
            return null;
        }

        RuntimeOptionSource? source = Text(row, "src") switch
        {
            "settings" => RuntimeOptionSource.Settings,
            "options" => RuntimeOptionSource.Options,
            "controls" => RuntimeOptionSource.Controls,
            "launcher" => RuntimeOptionSource.Launcher,
            _ => null
        };
        if (source is null || !IsSafeKey(key))
        {
            return null;
        }

        List<string> choices = [.. Array(row, "c").Select(ScalarText).OfType<string>()];
        bool free = Bool(row, "free");
        string? pattern = null;
        string? placeholder = Text(row, "ph");
        if (row.TryGetProperty("custom", out JsonElement custom) && custom.ValueKind == JsonValueKind.Object)
        {
            pattern = Text(custom, "pattern") is { Length: > 0 } p && IsUsablePattern(p) ? p : null;
            placeholder = Text(custom, "ph") ?? placeholder;
        }

        if (choices.Count == 0 && !free && pattern is null)
        {
            return null;
        }

        RuntimeOptionDependency? needs = null;
        if (row.TryGetProperty("needs", out JsonElement needsElement) && needsElement.ValueKind == JsonValueKind.Object &&
            Text(needsElement, "id") is { Length: > 0 } needsId)
        {
            needs = new RuntimeOptionDependency(
                needsId,
                [.. Array(needsElement, "on").Select(ScalarText).OfType<string>()],
                [.. Array(needsElement, "off").Select(ScalarText).OfType<string>()],
                Text(needsElement, "why"));
        }

        return new RuntimeOptionRow(
            key,
            source.Value,
            Text(row, "l") ?? key,
            Text(row, "a"),
            choices,
            Map(row, "names", static v => v ?? string.Empty),
            free,
            Bool(row, "restart"),
            Text(row, "rec"),
            Text(row, "dflt"),
            Vendor(Text(row, "card")),
            Map(row, "cardChoices", Vendor).Where(static kv => kv.Value is not null).ToDictionary(static kv => kv.Key, static kv => kv.Value!.Value, StringComparer.Ordinal),
            needs,
            pattern,
            placeholder,
            Bool(row, "slider"));
    }

    private static GpuVendor? Vendor(string? card) => card?.ToLowerInvariant() switch
    {
        "nvidia" => GpuVendor.Nvidia,
        "amd" => GpuVendor.Amd,
        "intel" => GpuVendor.Intel,
        _ => null
    };

    /// <summary>Keys become INI keys and environment names: letters, digits and underscores only.</summary>
    private static bool IsSafeKey(string key) => key.Length <= 64 && key.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static bool IsUsablePattern(string pattern)
    {
        try
        {
            _ = new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static IEnumerable<JsonElement> Array(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
            : [];

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) ? ScalarText(value) : null;

    private static string? ScalarText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null
    };

    private static bool Bool(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    private static Dictionary<string, T> Map<T>(JsonElement element, string name, Func<string?, T> convert)
    {
        Dictionary<string, T> map = new(StringComparer.Ordinal);
        if (element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in value.EnumerateObject())
            {
                map[property.Name] = convert(ScalarText(property.Value));
            }
        }

        return map;
    }

    private static Result<RuntimeOptionsManifest> Invalid(string reason) =>
        Result<RuntimeOptionsManifest>.Failure("runtime_options.invalid", $"{RuntimeOptionsManifest.FileName}: {reason}");
}

/// <summary>Defaults, validation and dependencies of declared options, as the runtime's own launcher applies them.</summary>
public static class RuntimeOptionRules
{
    /// <summary>The value an option has while its file does not name it.</summary>
    public static string DefaultOf(RuntimeOptionRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Source switch
        {
            RuntimeOptionSource.Settings => row.Default ?? "default",
            RuntimeOptionSource.Controls => row.Placeholder ?? string.Empty,
            _ => row.Default ?? row.Choices.FirstOrDefault() ?? row.Placeholder ?? "default"
        };
    }

    /// <summary>The current value of every declared option: what its file says, else its default.</summary>
    public static Dictionary<string, string> ReadValues(RuntimeOptionsManifest manifest, RuntimeOptionFileSet files)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(files);

        Dictionary<string, string> values = new(StringComparer.Ordinal);
        foreach (RuntimeOptionRow row in manifest.DistinctRows)
        {
            IReadOnlyDictionary<string, string> from = files.For(row.Source);
            string value = from.TryGetValue(row.Key, out string? stored) ? stored : DefaultOf(row);

            // An untouched option whose default is one of its choices shows that choice.
            if (value == "default" && row.Default is { } dflt)
            {
                value = dflt;
            }

            values[row.Id] = row.Source == RuntimeOptionSource.Options ? value.ToLowerInvariant() : value;
        }

        return values;
    }

    /// <summary>Whether a value can be written for this option (one of its choices, its own pattern, or free text).</summary>
    public static bool IsValid(RuntimeOptionRow row, string? value)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (value is null || value.Length > 512 || value.Any(static c => char.IsControl(c) || c is ';' or '#' or '\n' or '\r'))
        {
            return false;
        }

        if (row.Choices.Contains(value, StringComparer.Ordinal))
        {
            return true;
        }

        if (row.Source == RuntimeOptionSource.Settings && value == "default" && row.Default is null)
        {
            return true;
        }

        if (row.CustomPattern is { } pattern)
        {
            try
            {
                return Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        return row.IsFreeText;
    }

    /// <summary>
    /// Why an option does nothing as the others stand (its <c>needs</c>), or null when it applies. An untouched
    /// <c>default</c> counts as the game's own value where the game has written it (<c>title-values.ini</c>).
    /// </summary>
    public static string? IdleReason(
        RuntimeOptionRow row,
        IReadOnlyDictionary<string, string> values,
        IReadOnlyDictionary<string, string> gameDefaults)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(gameDefaults);

        if (row.Needs is not { } needs || !values.TryGetValue(needs.OptionId, out string? value))
        {
            return null;
        }

        string key = needs.OptionId[(needs.OptionId.IndexOf(':', StringComparison.Ordinal) + 1)..];
        if (value == "default" && gameDefaults.TryGetValue(key, out string? own))
        {
            value = own;
        }

        bool idle = (needs.On.Count > 0 && !needs.On.Contains(value, StringComparer.OrdinalIgnoreCase)) ||
                    (needs.Off.Count > 0 && needs.Off.Contains(value, StringComparer.OrdinalIgnoreCase));
        return idle ? needs.Why ?? string.Empty : null;
    }

    /// <summary>Whether an option is offered on this card: rows and choices may name one vendor (any when the card is unknown).</summary>
    public static bool IsForCard(RuntimeOptionRow row, GpuVendor card) =>
        row.Card is not { } vendor || card == GpuVendor.Unknown || vendor == card;

    public static bool IsChoiceForCard(RuntimeOptionRow row, string choice, GpuVendor card) =>
        !row.ChoiceCards.TryGetValue(choice, out GpuVendor vendor) || card == GpuVendor.Unknown || vendor == card;
}

/// <summary>The four files declared options live in, as read.</summary>
public sealed record RuntimeOptionFileSet(
    IReadOnlyDictionary<string, string> Settings,
    IReadOnlyDictionary<string, string> Options,
    IReadOnlyDictionary<string, string> Controls,
    IReadOnlyDictionary<string, string> Launcher)
{
    public static RuntimeOptionFileSet Empty { get; } = new(
        new Dictionary<string, string>(), new Dictionary<string, string>(), new Dictionary<string, string>(), new Dictionary<string, string>());

    public IReadOnlyDictionary<string, string> For(RuntimeOptionSource source) => source switch
    {
        RuntimeOptionSource.Settings => Settings,
        RuntimeOptionSource.Controls => Controls,
        RuntimeOptionSource.Launcher => Launcher,
        _ => Options
    };
}

/// <summary>
/// Reading and writing the option files the way the runtime's launcher does: <c>key = value</c> lines, every other
/// line kept. A key is replaced where it stands (in any section); a new <c>settings.ini</c> key goes under
/// <c>[picture]</c>. <c>launcher.ini</c> keeps the console (<c>x</c> or <c>s</c>) on its first line.
/// </summary>
public static class RuntimeOptionFiles
{
    /// <summary>The title's settings, below the data folder (<c>LARP_DATA_DIR</c>).</summary>
    public static readonly string SettingsRelativePath = Path.Combine("7952987A", "settings.ini");

    /// <summary>What <c>default</c> stands for: the game's own values, written by larp at every start.</summary>
    public static readonly string GameValuesRelativePath = Path.Combine("7952987A", "title-values.ini");

    public const string ControlsFileName = "controls.ini";
    public const string LauncherFileName = "launcher.ini";
    public const string SettingsSection = "picture";

    /// <summary>Every <c>key = value</c> of a document, whatever its section, keys lower-cased (first one wins).</summary>
    public static Dictionary<string, string> Flatten(IniDocument? document)
    {
        Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
        if (document is null)
        {
            return values;
        }

        foreach (IniLine line in document.Lines)
        {
            if (line.Kind == IniLineKind.KeyValue && line.Key is { Length: > 0 } key && line.Value is not null)
            {
                values.TryAdd(key.Trim().ToLowerInvariant(), line.Value.Trim());
            }
        }

        return values;
    }

    /// <summary>Sets a key where it already stands, else adds it (under <paramref name="newKeySection"/> when given).</summary>
    public static void Set(IniDocument document, string key, string value, string? newKeySection = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);

        string? section = null;
        foreach (IniLine line in document.Lines)
        {
            if (line.Kind == IniLineKind.Section)
            {
                section = line.SectionName;
            }
            else if (line.Kind == IniLineKind.KeyValue && string.Equals(line.Key?.Trim(), key, StringComparison.OrdinalIgnoreCase))
            {
                document.SetValue(line.Key!, value, section);
                return;
            }
        }

        document.SetValue(key, value, newKeySection);
    }

    /// <summary>The <c>launcher.ini</c> switches (the console line is not one of them).</summary>
    public static Dictionary<string, string> ReadLauncher(string? text)
    {
        Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(text))
        {
            return values;
        }

        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        foreach (string line in lines.Skip(IsConsoleLine(lines[0]) ? 1 : 0))
        {
            int equals = line.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0 && line[..equals].Trim() is { Length: > 0 } key && key.All(static c => char.IsAsciiLetterLower(c) || c == '_'))
            {
                values[key] = line[(equals + 1)..].Trim();
            }
        }

        return values;
    }

    /// <summary>The new <c>launcher.ini</c> text: its console line (Series X when it had none), then every switch sorted.</summary>
    public static string WriteLauncher(string? existingText, IReadOnlyDictionary<string, string> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);

        string? first = existingText?.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')[0];
        string console = first is not null && IsConsoleLine(first) ? first.Trim() : "x";
        Dictionary<string, string> values = ReadLauncher(existingText);
        foreach (KeyValuePair<string, string> change in changes)
        {
            values[change.Key] = change.Value;
        }

        IEnumerable<string> lines = values
            .OrderBy(static kv => kv.Key, StringComparer.Ordinal)
            .Select(static kv => $"{kv.Key} = {kv.Value}");
        return string.Join(Environment.NewLine, new[] { console }.Concat(lines)) + Environment.NewLine;
    }

    private static bool IsConsoleLine(string line) => line.Trim() is "x" or "s";
}

/// <summary>
/// The start script's own switches (<c>launcher.ini</c>, larp-amd's <c>launch2.ps1</c>) as <c>LARP_*</c>, with its
/// defaults: multi-threaded draw lists are on unless turned off. <c>advanced</c> takes <c>NAME=value</c> pairs
/// separated by <c>;</c>; the folders LL manages cannot be set there.
/// </summary>
public static class RuntimeLauncherSwitches
{
    private static readonly HashSet<string> ManagedByLauncher = new(StringComparer.Ordinal) { "LARP_DATA_DIR", "LARP_CACHE_DIR" };

    public static Dictionary<string, string> Build(IReadOnlyDictionary<string, string> launcherValues)
    {
        ArgumentNullException.ThrowIfNull(launcherValues);

        string Get(string key, string fallback) =>
            launcherValues.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : fallback;

        Dictionary<string, string> env = new(StringComparer.Ordinal);
        string overlay = Get("perf_overlay", "off").ToLowerInvariant();
        if (overlay is "on" or "large")
        {
            env["LARP_PERF_OVERLAY"] = "1";
        }
        else if (overlay == "small")
        {
            env["LARP_PERF_OVERLAY"] = "mini";
        }

        if (Get("defer_lists", "on").Equals("on", StringComparison.OrdinalIgnoreCase))
        {
            env["LARP_DEFER_LISTS"] = "1";
        }

        string priority = Get("list_priority", "above").ToLowerInvariant();
        if (priority != "above" && priority.All(char.IsAsciiLetterLower))
        {
            env["LARP_THIN_PRIORITY"] = priority;
        }

        string unpack = Get("unpack_threads", "default");
        if (int.TryParse(unpack, NumberStyles.Integer, CultureInfo.InvariantCulture, out int threads) && threads is > 0 and <= 64)
        {
            env["LARP_DSTORAGE_WORKERS"] = threads.ToString(CultureInfo.InvariantCulture);
        }

        string advanced = Get("advanced", "none");
        if (!advanced.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            foreach (string pair in advanced.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int equals = pair.IndexOf('=', StringComparison.Ordinal);
                if (equals <= 0)
                {
                    continue;
                }

                string name = pair[..equals].Trim().ToUpperInvariant();
                name = name.StartsWith("LARP_", StringComparison.Ordinal) ? name : "LARP_" + name;
                if (name.Length > 5 && name.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_') && !ManagedByLauncher.Contains(name))
                {
                    env[name] = pair[(equals + 1)..].Trim();
                }
            }
        }

        return env;
    }
}

/// <summary>
/// Declared options that LL already sets in its own pages, so they are not offered twice: the <c>options.ini</c> keys
/// LL writes from its profile, and the <c>settings.ini</c> keys whose <c>LARP_*</c> (named in that file) LL passes at
/// launch, which wins over the file.
/// </summary>
public static class RuntimeOptionOverrides
{
    /// <summary><c>settings.ini</c> keys and the variable that wins over each (from the comments larp writes there).</summary>
    public static IReadOnlyDictionary<string, string> SettingsEnvironment { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["language"] = "LARP_LANGUAGE",
        ["resolution"] = "LARP_RESOLUTION",
        ["frame_rate"] = "LARP_FRAME_RATE",
        ["upscaler"] = "LARP_UPSCALER",
        ["upscaler_mode"] = "LARP_UPSCALER_SCALE",
        ["upscaler_sharpening"] = "LARP_SHARPENING",
        ["exposure"] = "LARP_EXPOSURE",
        ["borderless"] = "LARP_BORDERLESS",
        ["frame_generation"] = "LARP_FRAME_GENERATION",
        ["frame_generator"] = "LARP_FRAME_GENERATOR",
        ["reflex"] = "LARP_REFLEX",
        ["texture_detail"] = "LARP_TEXTURE_DETAIL",
        ["antilag2"] = "LARP_ANTILAG2"
    };

    /// <summary><c>options.ini</c> keys that are LL's own choices (Graphics and Controls), besides those LL writes.</summary>
    private static readonly string[] OwnOptions = ["prompts"];

    /// <summary>Whether LL sets this option elsewhere, given the keys LL writes to <c>options.ini</c> and the launch environment.</summary>
    public static bool IsSetByLauncher(
        RuntimeOptionRow row,
        IEnumerable<string> optionsKeysWrittenByLauncher,
        IReadOnlyDictionary<string, string> launchEnvironment)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(optionsKeysWrittenByLauncher);
        ArgumentNullException.ThrowIfNull(launchEnvironment);

        return row.Source switch
        {
            RuntimeOptionSource.Options => OwnOptions.Contains(row.Key, StringComparer.OrdinalIgnoreCase) ||
                                           optionsKeysWrittenByLauncher.Contains(row.Key, StringComparer.OrdinalIgnoreCase),
            RuntimeOptionSource.Settings => SettingsEnvironment.TryGetValue(row.Key, out string? variable) && launchEnvironment.ContainsKey(variable),
            _ => false
        };
    }
}

/// <summary>
/// The declared options of one installation as they stand: the manifest, each option's value, the game's own values
/// (what <c>default</c> stands for in <c>settings.ini</c>) and the <c>LARP_*</c> its <c>options.ini</c> turns into.
/// </summary>
public sealed record RuntimeOptionsSnapshot(
    RuntimeOptionsManifest Manifest,
    IReadOnlyDictionary<string, string> Values,
    IReadOnlyDictionary<string, string> GameDefaults,
    IReadOnlyDictionary<string, string> OptionsEnvironment);
