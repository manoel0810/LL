using System.Text.RegularExpressions;

namespace LL.Core.Localization;

/// <summary>
/// Pure localization resolver supporting gradual external JSON translations,
/// deterministic fallback (<c>exact -&gt; prefix -&gt; pt-BR -&gt; en-US -&gt; [missing:key]</c>),
/// and named placeholder interpolation.
/// </summary>
public sealed partial class LocalizationResolver : ILocalizationService
{
    public const string DefaultBaselineLocale = "pt-BR";
    public const string SecondaryFallbackLocale = "en-US";

    private readonly string _baselineLocale;
    private readonly Dictionary<string, LocaleCatalog> _catalogs = new(StringComparer.OrdinalIgnoreCase);

    public LocalizationResolver(string baselineLocale = DefaultBaselineLocale)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baselineLocale);
        _baselineLocale = baselineLocale;
        CurrentLocaleCode = baselineLocale;
    }

    public event EventHandler? CurrentLocaleChanged;

    public string CurrentLocaleCode { get; private set; }

    public IReadOnlyList<LocaleDescriptor> AvailableLocales =>
        [.. _catalogs.Values
            .Select(static c => c.Descriptor)
            .OrderBy(static d => d.NativeName, StringComparer.OrdinalIgnoreCase)];

    public void LoadCatalogs(IEnumerable<LocaleCatalog> catalogs)
    {
        ArgumentNullException.ThrowIfNull(catalogs);

        _catalogs.Clear();
        foreach (LocaleCatalog catalog in catalogs)
        {
            if (string.IsNullOrWhiteSpace(catalog.Descriptor.Code))
            {
                continue;
            }

            if (_catalogs.TryGetValue(catalog.Descriptor.Code, out LocaleCatalog? existing))
            {
                // Later catalogs (e.g. user workspace overrides) extend and override earlier entries.
                Dictionary<string, string> merged = new(existing.Entries, StringComparer.Ordinal);
                foreach (KeyValuePair<string, string> kvp in catalog.Entries)
                {
                    merged[kvp.Key] = kvp.Value;
                }

                _catalogs[catalog.Descriptor.Code] = new LocaleCatalog(catalog.Descriptor, merged);
            }
            else
            {
                _catalogs[catalog.Descriptor.Code] = new LocaleCatalog(
                    catalog.Descriptor,
                    new Dictionary<string, string>(catalog.Entries, StringComparer.Ordinal));
            }
        }

        if (!_catalogs.ContainsKey(CurrentLocaleCode) && _catalogs.ContainsKey(_baselineLocale))
        {
            CurrentLocaleCode = _baselineLocale;
        }

        CurrentLocaleChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool SetLocale(string localeCode)
    {
        if (string.IsNullOrWhiteSpace(localeCode))
        {
            return false;
        }

        string normalized = localeCode.Trim();
        if (!_catalogs.ContainsKey(normalized))
        {
            return false;
        }

        if (string.Equals(CurrentLocaleCode, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        CurrentLocaleCode = _catalogs[normalized].Descriptor.Code;
        CurrentLocaleChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public string Translate(string key, IReadOnlyDictionary<string, string>? parameters = null)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return "[missing:]";
        }

        string? raw = ResolveRawTemplate(key);
        if (raw is null)
        {
            return $"[missing:{key}]";
        }

        if (parameters is null || parameters.Count == 0)
        {
            return raw;
        }

        return PlaceholderRegex().Replace(raw, match =>
        {
            string name = match.Groups[1].Value;
            return parameters.TryGetValue(name, out string? replacement)
                ? replacement
                : match.Value;
        });
    }

    public LocaleCoverage GetCoverage(string localeCode)
    {
        if (!_catalogs.TryGetValue(_baselineLocale, out LocaleCatalog? baseline))
        {
            return new LocaleCoverage(0, 0);
        }

        int total = baseline.Entries.Count;
        if (total == 0)
        {
            return new LocaleCoverage(0, 0);
        }

        if (!_catalogs.TryGetValue(localeCode, out LocaleCatalog? target))
        {
            return new LocaleCoverage(0, total);
        }

        int translated = 0;
        foreach (string key in baseline.Entries.Keys)
        {
            if (target.Entries.TryGetValue(key, out string? val) && !string.IsNullOrWhiteSpace(val))
            {
                translated++;
            }
        }

        return new LocaleCoverage(translated, total);
    }

    private string? ResolveRawTemplate(string key)
    {
        if (TryGetEntry(CurrentLocaleCode, key, out string? exact))
        {
            return exact;
        }

        string? prefix = ExtractLanguagePrefix(CurrentLocaleCode);
        if (prefix is not null && TryGetEntry(prefix, key, out string? prefixMatch))
        {
            return prefixMatch;
        }

        if (!string.Equals(CurrentLocaleCode, _baselineLocale, StringComparison.OrdinalIgnoreCase) &&
            TryGetEntry(_baselineLocale, key, out string? baselineMatch))
        {
            return baselineMatch;
        }

        if (!string.Equals(_baselineLocale, SecondaryFallbackLocale, StringComparison.OrdinalIgnoreCase) &&
            TryGetEntry(SecondaryFallbackLocale, key, out string? secondaryMatch))
        {
            return secondaryMatch;
        }

        return null;
    }

    private bool TryGetEntry(string localeCode, string key, out string? value)
    {
        if (_catalogs.TryGetValue(localeCode, out LocaleCatalog? catalog) &&
            catalog.Entries.TryGetValue(key, out string? found) &&
            !string.IsNullOrWhiteSpace(found))
        {
            value = found;
            return true;
        }

        value = null;
        return false;
    }

    private static string? ExtractLanguagePrefix(string localeCode)
    {
        int dashIndex = localeCode.IndexOf('-');
        return dashIndex > 0 ? localeCode[..dashIndex] : null;
    }

    [GeneratedRegex(@"\{([a-zA-Z0-9_]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderRegex();
}
