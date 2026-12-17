using LL.Core.Abstractions;
using LL.Core.Runtimes;
using LL.Infrastructure.Runtimes;
using LL.Infrastructure.System;
using LL.Tests.Runtimes;
using Xunit;

namespace LL.Tests.Infrastructure;

public sealed class RuntimeCatalogServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ll-catalog-{Guid.NewGuid():N}");
    private readonly WorkspacePaths _paths;

    public RuntimeCatalogServiceTests()
    {
        _paths = new WorkspacePaths(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        Directory.CreateDirectory(_paths.BundledRuntimeCatalogDirectory);
        foreach (string file in Directory.GetFiles(RuntimeTestData.CatalogDirectory, "*.json"))
        {
            File.Copy(file, Path.Combine(_paths.BundledRuntimeCatalogDirectory, Path.GetFileName(file)));
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task GetCatalog_LoadsBundledRuntimesOnceAndCaches()
    {
        JsonRuntimeCatalogService service = new(_paths);

        RuntimeCatalogLoadReport first = await service.GetCatalogAsync();
        RuntimeCatalogLoadReport second = await service.GetCatalogAsync();

        Assert.Same(first, second);
        Assert.Empty(first.Issues);
        Assert.Equal([RuntimeIds.LarpAmd, RuntimeIds.LarpCity, RuntimeIds.Vodka, RuntimeIds.LarpCityNeo, RuntimeIds.MiniXS, RuntimeIds.VictoryBogdy], first.Catalog.Runtimes.Select(static r => r.Id));
        Assert.All(first.Catalog.Runtimes, static r => Assert.True(r.IsBuiltIn));
    }

    [Fact]
    public async Task UserFolder_AddsForksOverridesByIdAndReportsBadFilesWithoutFailing()
    {
        Directory.CreateDirectory(_paths.UserRuntimeCatalogDirectory);
        string cityJson = await File.ReadAllTextAsync(Path.Combine(RuntimeTestData.CatalogDirectory, "larpcity.json"));
        await WriteUserFileAsync("larpcity.json", cityJson.Replace("\"displayName\": \"LarpCity\"", "\"displayName\": \"LarpCity (mine)\"", StringComparison.Ordinal));
        await WriteUserFileAsync("vida-larp.json", cityJson.Replace("\"id\": \"larpcity\"", "\"id\": \"vida-larp\"", StringComparison.Ordinal));
        await WriteUserFileAsync("broken.json", "{ not json");
        await WriteUserFileAsync("renamed.json", cityJson);
        await WriteUserFileAsync("huge.json", new string(' ', (int)JsonRuntimeCatalogService.MaxManifestBytes + 1));
        await WriteUserFileAsync("notes.txt", "ignored");

        RuntimeCatalogLoadReport report = await new JsonRuntimeCatalogService(_paths).GetCatalogAsync();

        Assert.Equal(["larp-amd", "larpcity", "vodka", "vida-larp", "larpcity-neo", "minixs", "victory-bogdy"], report.Catalog.Runtimes.Select(static r => r.Id));
        RuntimeManifest city = report.Catalog.Find(RuntimeIds.LarpCity)!;
        Assert.Equal("LarpCity (mine)", city.DisplayName);
        Assert.False(city.IsBuiltIn);

        Assert.Equal(["broken.json", "huge.json", "renamed.json"], report.Issues.Select(static i => Path.GetFileName(i.FilePath)).Order(StringComparer.Ordinal));
        Assert.Contains(report.Issues, static i => i.Message.Contains("does not match the file name", StringComparison.Ordinal));
        Assert.Contains(report.Issues, static i => i.Message.Contains("invalid JSON", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reload_PicksUpFilesAddedAfterTheFirstLoad()
    {
        JsonRuntimeCatalogService service = new(_paths);
        Assert.Null((await service.GetCatalogAsync()).Catalog.Find("vida-larp"));

        Directory.CreateDirectory(_paths.UserRuntimeCatalogDirectory);
        string cityJson = await File.ReadAllTextAsync(Path.Combine(RuntimeTestData.CatalogDirectory, "larpcity.json"));
        await WriteUserFileAsync("vida-larp.json", cityJson.Replace("\"id\": \"larpcity\"", "\"id\": \"vida-larp\"", StringComparison.Ordinal));

        Assert.Null((await service.GetCatalogAsync()).Catalog.Find("vida-larp"));
        Assert.NotNull((await service.ReloadAsync()).Catalog.Find("vida-larp"));
        Assert.NotNull((await service.GetCatalogAsync()).Catalog.Find("vida-larp"));
    }

    [Fact]
    public async Task MissingFolders_GiveAnEmptyCatalog()
    {
        WorkspacePaths empty = new(Path.Combine(_tempDir, "none-app"), Path.Combine(_tempDir, "none-ws"));
        RuntimeCatalogLoadReport report = await new JsonRuntimeCatalogService(empty).GetCatalogAsync();

        Assert.Empty(report.Catalog.Runtimes);
        Assert.Null(report.Catalog.DefaultRuntime);
        Assert.Empty(report.Issues);
    }

    private Task WriteUserFileAsync(string name, string content) =>
        File.WriteAllTextAsync(Path.Combine(_paths.UserRuntimeCatalogDirectory, name), content);
}
