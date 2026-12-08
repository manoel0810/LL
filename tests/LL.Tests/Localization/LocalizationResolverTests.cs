using System.Text.Json;
using LL.Core.Localization;
using Xunit;

namespace LL.Tests.Localization;

public sealed class LocalizationResolverTests
{
    [Fact]
    public void Translate_PtBrInitialBaselineAndPartialFallback_ResolvesDeterministically()
    {
        LocalizationResolver resolver = new();
        LocaleCatalog ptBr = new(
            new LocaleDescriptor("pt-BR", "Português (Brasil)", "Portuguese (Brazil)"),
            new Dictionary<string, string>
            {
                ["nav.play"] = "Jogar",
                ["play.recommended_badge"] = "Recomendado para {vramGb} GB VRAM ({consoleProfile})"
            });
        LocaleCatalog esPrefix = new(
            new LocaleDescriptor("es", "Español", "Spanish"),
            new Dictionary<string, string>
            {
                ["nav.play"] = "Jugar"
            });
        LocaleCatalog esAr = new(
            new LocaleDescriptor("es-AR", "Español (Argentina)", "Spanish (Argentina)"),
            new Dictionary<string, string>());

        resolver.LoadCatalogs([ptBr, esPrefix, esAr]);

        Assert.Equal("pt-BR", resolver.CurrentLocaleCode);
        Assert.Equal(
            "Recomendado para 16 GB VRAM (Series X)",
            resolver.Translate(
                "play.recommended_badge",
                new Dictionary<string, string>
                {
                    ["vramGb"] = "16",
                    ["consoleProfile"] = "Series X"
                }));

        // Switch to es-AR: "nav.play" resolves via "es" prefix, while "play.recommended_badge" falls back to "pt-BR".
        bool switched = resolver.SetLocale("es-AR");
        Assert.True(switched);
        Assert.Equal("Jugar", resolver.Translate("nav.play"));
        Assert.Equal(
            "Recomendado para 8 GB VRAM (Series S)",
            resolver.Translate(
                "play.recommended_badge",
                new Dictionary<string, string>
                {
                    ["vramGb"] = "8",
                    ["consoleProfile"] = "Series S"
                }));
        Assert.Equal("[missing:unknown.key]", resolver.Translate("unknown.key"));
    }

    [Fact]
    public void LoadCatalogs_UserOverrideCatalog_MergesOverBundledKeysAndFiresEvent()
    {
        LocalizationResolver resolver = new();
        int eventCount = 0;
        resolver.CurrentLocaleChanged += (_, _) => eventCount++;

        LocaleCatalog bundled = new(
            new LocaleDescriptor("pt-BR", "Português (Brasil)", "Portuguese (Brazil)"),
            new Dictionary<string, string>
            {
                ["nav.play"] = "Jogar",
                ["nav.settings"] = "Configurações"
            });
        LocaleCatalog userOverride = new(
            new LocaleDescriptor("pt-BR", "Português (Brasil)", "Portuguese (Brazil)", Author: "Modder"),
            new Dictionary<string, string>
            {
                ["nav.play"] = "Iniciar Jogo"
            });

        resolver.LoadCatalogs([bundled, userOverride]);

        Assert.Equal("Iniciar Jogo", resolver.Translate("nav.play"));
        Assert.Equal("Configurações", resolver.Translate("nav.settings"));
        Assert.Equal(1, eventCount);
        Assert.False(resolver.SetLocale("fr-FR"));
    }

    [Fact]
    public void GetCoverage_PartialCatalog_ComputesAccuratePercentage()
    {
        LocalizationResolver resolver = new();
        LocaleCatalog ptBr = new(
            new LocaleDescriptor("pt-BR", "Português (Brasil)", "Portuguese (Brazil)"),
            new Dictionary<string, string>
            {
                ["a"] = "1",
                ["b"] = "2",
                ["c"] = "3",
                ["d"] = "4"
            });
        LocaleCatalog enUs = new(
            new LocaleDescriptor("en-US", "English (US)", "English (US)"),
            new Dictionary<string, string>
            {
                ["a"] = "1",
                ["b"] = "2",
                ["c"] = " " // blank value should not count as translated
            });

        resolver.LoadCatalogs([ptBr, enUs]);

        LocaleCoverage coverage = resolver.GetCoverage("en-US");
        Assert.Equal(2, coverage.TranslatedCount);
        Assert.Equal(4, coverage.TotalBaselineCount);
        Assert.Equal(50.0, coverage.Percentage);
    }

    [Fact]
    public void BundledPtBrCatalog_HasValidSchemaAndRequiredKeys()
    {
        string path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "locales", "pt-BR.json"));
        Assert.True(File.Exists(path), $"Expected pt-BR catalog at '{path}'.");

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = doc.RootElement;
        Assert.True(root.TryGetProperty("_meta", out JsonElement meta));
        Assert.Equal("pt-BR", meta.GetProperty("code").GetString());
        Assert.Equal("Português (Brasil)", meta.GetProperty("nativeName").GetString());
        Assert.True(root.TryGetProperty("nav.play", out _));
        Assert.True(root.TryGetProperty("crash.device_removed", out _));
    }

    [Fact]
    public void Translate_SecondaryEnUsFallbackAndEdgeCases_HandledSafely()
    {
        LocalizationResolver resolver = new();
        LocaleCatalog ptBr = new(
            new LocaleDescriptor("pt-BR", "Português (Brasil)", "Portuguese (Brazil)", "ltr", "LL"),
            new Dictionary<string, string>
            {
                ["only.pt"] = "Somente PT"
            });
        LocaleCatalog enUs = new(
            new LocaleDescriptor("en-US", "English (US)", "English (US)"),
            new Dictionary<string, string>
            {
                ["only.en"] = "English fallback {unknownPlaceholder}"
            });

        resolver.LoadCatalogs([ptBr, enUs]);

        Assert.Equal(2, resolver.AvailableLocales.Count);
        Assert.Equal("English fallback {unknownPlaceholder}", resolver.Translate("only.en", new Dictionary<string, string> { ["other"] = "x" }));
        Assert.Equal("[missing:]", resolver.Translate("   "));
        Assert.False(resolver.SetLocale("   "));
        Assert.True(resolver.SetLocale("pt-BR"));
        Assert.Equal(0, resolver.GetCoverage("fr-FR").TranslatedCount);
        Assert.Equal(0.0, resolver.GetCoverage("fr-FR").Percentage);

        LocalizationResolver emptyResolver = new();
        emptyResolver.LoadCatalogs([new LocaleCatalog(new LocaleDescriptor(" ", "Blank", "Blank"), new Dictionary<string, string>())]);
        Assert.Equal(0, emptyResolver.GetCoverage("pt-BR").TotalBaselineCount);
        Assert.Equal(100.0, emptyResolver.GetCoverage("pt-BR").Percentage);
    }
}
