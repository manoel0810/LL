using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace LL.Tests.Localization;

/// <summary>
/// Governance for the two official languages: every key in <c>pt-BR.json</c> (the baseline) must exist in
/// <c>en-US.json</c> and vice versa, no value may be empty, and both must use the same <c>{placeholders}</c>.
/// </summary>
public sealed partial class LocaleCatalogParityTests
{
    private static readonly string LocalesDirectory = Path.GetFullPath(
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "locales"));

    public static TheoryData<string> OfficialLocales => new() { "pt-BR", "en-US" };

    [Fact]
    public void EnUs_HasExactlyTheBaselineKeys()
    {
        Dictionary<string, string> ptBr = LoadEntries("pt-BR");
        Dictionary<string, string> enUs = LoadEntries("en-US");

        string[] missing = [.. ptBr.Keys.Except(enUs.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        string[] extra = [.. enUs.Keys.Except(ptBr.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal)];

        Assert.True(missing.Length == 0, $"Missing in en-US.json: {string.Join(", ", missing)}");
        Assert.True(extra.Length == 0, $"Only in en-US.json (add them to pt-BR.json too): {string.Join(", ", extra)}");
    }

    [Fact]
    public void EnUs_UsesTheSamePlaceholdersAsBaseline()
    {
        Dictionary<string, string> ptBr = LoadEntries("pt-BR");
        Dictionary<string, string> enUs = LoadEntries("en-US");

        List<string> mismatches = [];
        foreach ((string key, string baseline) in ptBr)
        {
            if (!enUs.TryGetValue(key, out string? translated))
            {
                continue;
            }

            string expected = string.Join(",", Placeholders(baseline));
            string actual = string.Join(",", Placeholders(translated));
            if (!string.Equals(expected, actual, StringComparison.Ordinal))
            {
                mismatches.Add($"{key}: pt-BR [{expected}] vs en-US [{actual}]");
            }
        }

        Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));
    }

    [Theory]
    [MemberData(nameof(OfficialLocales))]
    public void OfficialLocale_HasValidMetadataAndNoEmptyValues(string code)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(LocalesDirectory, $"{code}.json")));
        JsonElement meta = doc.RootElement.GetProperty("_meta");
        Assert.Equal(code, meta.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(meta.GetProperty("nativeName").GetString()));

        string[] empty = [.. LoadEntries(code).Where(static e => string.IsNullOrWhiteSpace(e.Value)).Select(static e => e.Key)];
        Assert.True(empty.Length == 0, $"Empty values in {code}.json: {string.Join(", ", empty)}");
    }

    private static Dictionary<string, string> LoadEntries(string code)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(LocalesDirectory, $"{code}.json")));
        Dictionary<string, string> entries = new(StringComparer.Ordinal);
        foreach (JsonProperty property in doc.RootElement.EnumerateObject())
        {
            if (property.Name == "_meta")
            {
                continue;
            }

            Assert.True(property.Value.ValueKind == JsonValueKind.String, $"{code}.json: '{property.Name}' must be a string.");
            Assert.True(entries.TryAdd(property.Name, property.Value.GetString()!), $"{code}.json: '{property.Name}' is declared twice.");
        }

        return entries;
    }

    private static IEnumerable<string> Placeholders(string value) =>
        PlaceholderRegex().Matches(value).Select(static m => m.Value).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);

    [GeneratedRegex(@"\{[A-Za-z][A-Za-z0-9_]*\}")]
    private static partial Regex PlaceholderRegex();
}
