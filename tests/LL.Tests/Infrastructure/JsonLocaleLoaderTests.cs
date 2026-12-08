using LL.Core.Common;
using LL.Core.Localization;
using LL.Infrastructure.Localization;
using LL.Infrastructure.System;
using Xunit;

namespace LL.Tests.Infrastructure;

public sealed class JsonLocaleLoaderTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ll-i18n-test-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task LoadAllAsync_BundledUserOverrideAndMalformedJson_LoadsValidAndMergesCleanly()
    {
        string appDir = Path.Combine(_tempDir, "app");
        string wsDir = Path.Combine(_tempDir, "ws");
        WorkspacePaths paths = new(appDir, wsDir);

        Directory.CreateDirectory(paths.BundledLocalesDirectory);
        Directory.CreateDirectory(paths.UserLocalesDirectory);

        await File.WriteAllTextAsync(
            Path.Combine(paths.BundledLocalesDirectory, "pt-BR.json"),
            """
            {
              "_meta": {
                "code": "pt-BR",
                "nativeName": "Português (Brasil)",
                "englishName": "Portuguese (Brazil)"
              },
              "nav.play": "Jogar",
              "nav.settings": "Configurações"
            }
            """);

        // Malformed JSON should be ignored gracefully without throwing or blocking startup.
        await File.WriteAllTextAsync(
            Path.Combine(paths.UserLocalesDirectory, "broken.json"),
            "{ invalid json !!!");

        // User override modifies nav.play and adds a brand-new community language es-ES.
        await File.WriteAllTextAsync(
            Path.Combine(paths.UserLocalesDirectory, "pt-BR.json"),
            """
            {
              "_meta": {
                "code": "pt-BR",
                "nativeName": "Português (Brasil)",
                "englishName": "Portuguese (Brazil)"
              },
              "nav.play": "Iniciar"
            }
            """);

        await File.WriteAllTextAsync(
            Path.Combine(paths.UserLocalesDirectory, "es-ES.json"),
            """
            {
              "_meta": {
                "code": "es-ES",
                "nativeName": "Español (España)",
                "englishName": "Spanish (Spain)"
              },
              "nav.play": "Jugar"
            }
            """);

        JsonLocaleLoader loader = new(paths);
        Result<IReadOnlyList<LocaleCatalog>> result = await loader.LoadAllAsync();

        Assert.True(result.IsSuccess);
        LocalizationResolver resolver = new();
        resolver.LoadCatalogs(result.Value);

        Assert.Equal("Iniciar", resolver.Translate("nav.play"));
        Assert.Equal("Configurações", resolver.Translate("nav.settings"));
        Assert.Equal(2, resolver.AvailableLocales.Count);
        Assert.True(resolver.SetLocale("es-ES"));
        Assert.Equal("Jugar", resolver.Translate("nav.play"));
        Assert.Equal("Configurações", resolver.Translate("nav.settings"));
    }
}
