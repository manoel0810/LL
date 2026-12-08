using LL.Core.Common;

namespace LL.Core.Localization;

/// <summary>
/// Metadata describing an external UTF-8 JSON language catalog.
/// </summary>
public sealed record LocaleDescriptor(
    string Code,
    string NativeName,
    string EnglishName,
    string Direction = "ltr",
    string? Author = null);

/// <summary>
/// Complete or partial translation catalog loaded from <c>locales/&lt;bcp47&gt;.json</c>.
/// </summary>
public sealed record LocaleCatalog(
    LocaleDescriptor Descriptor,
    IReadOnlyDictionary<string, string> Entries);

/// <summary>
/// Translation completeness metrics relative to the baseline catalog.
/// </summary>
public sealed record LocaleCoverage(int TranslatedCount, int TotalBaselineCount)
{
    public double Percentage => TotalBaselineCount <= 0
        ? 100.0
        : Math.Round(Math.Min(100.0, TranslatedCount * 100.0 / TotalBaselineCount), 1);
}

/// <summary>
/// Discovers and parses bundled and user-override locale catalogs without hardcoding languages.
/// </summary>
public interface ILocaleLoader
{
    public Task<Result<IReadOnlyList<LocaleCatalog>>> LoadAllAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Resolves localized strings dynamically with deterministic fallback and live language switching.
/// </summary>
public interface ILocalizationService
{
    public event EventHandler? CurrentLocaleChanged;

    public string CurrentLocaleCode { get; }

    public IReadOnlyList<LocaleDescriptor> AvailableLocales { get; }

    public void LoadCatalogs(IEnumerable<LocaleCatalog> catalogs);

    public bool SetLocale(string localeCode);

    public string Translate(string key, IReadOnlyDictionary<string, string>? parameters = null);

    public LocaleCoverage GetCoverage(string localeCode);
}
