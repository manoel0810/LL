using System.Net;
using System.Text;
using System.Text.Json;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Runtimes;
using LL.Infrastructure.Runtimes;
using LL.Infrastructure.System;
using LL.Tests.Runtimes;
using Xunit;

namespace LL.Tests.Infrastructure;

public sealed class RuntimeCatalogSyncServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ll-catalog-sync-{Guid.NewGuid():N}");
    private readonly WorkspacePaths _paths;

    public RuntimeCatalogSyncServiceTests()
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
    public async Task SyncAsync_DownloadsValidManifest_UpdatesCatalog_AndSkipsUnchangedOnSecondRun()
    {
        string larpAmdJson = await File.ReadAllTextAsync(Path.Combine(RuntimeTestData.CatalogDirectory, "larp-amd.json"));
        string updatedJson = larpAmdJson.Replace("\"down\": true", "\"down\": false", StringComparison.Ordinal);
        if (updatedJson == larpAmdJson)
        {
            updatedJson = larpAmdJson.Replace("\"down\": false", "\"down\": true", StringComparison.Ordinal);
        }

        const string downloadUrl = "https://raw.githubusercontent.com/manoel0810/LL/main/runtimes-catalog/larp-amd.json";
        string listingPayload = JsonSerializer.Serialize(new[]
        {
            new { type = "file", name = "larp-amd.json", download_url = downloadUrl, size = Encoding.UTF8.GetByteCount(updatedJson) },
            new { type = "file", name = "README.md", download_url = "https://raw.githubusercontent.com/manoel0810/LL/main/runtimes-catalog/README.md", size = 100 }
        });

        using HttpClient http = new(new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri.Contains("/contents/runtimes-catalog", StringComparison.Ordinal))
            {
                return JsonResponse(listingPayload);
            }

            if (req.RequestUri.AbsoluteUri == downloadUrl)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(updatedJson, Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        JsonRuntimeCatalogService catalog = new(_paths);
        RuntimeCatalogSyncService sync = new(http, _paths, catalog);

        Result<RuntimeCatalogSyncOutcome> first = await sync.SyncAsync();
        Assert.True(first.IsSuccess);
        Assert.Equal(1, first.Value.UpdatedFiles);
        Assert.Equal(0, first.Value.UnchangedFiles);
        Assert.Empty(first.Value.SkippedFiles);
        Assert.True(File.Exists(Path.Combine(_paths.RemoteRuntimeCatalogDirectory, "larp-amd.json")));

        RuntimeCatalogLoadReport report = await catalog.GetCatalogAsync();
        RuntimeManifest? larpAmd = report.Catalog.Find(RuntimeIds.LarpAmd);
        Assert.NotNull(larpAmd);
        Assert.True(larpAmd!.IsBuiltIn);

        Result<RuntimeCatalogSyncOutcome> second = await sync.SyncAsync();
        Assert.True(second.IsSuccess);
        Assert.Equal(0, second.Value.UpdatedFiles);
        Assert.Equal(1, second.Value.UnchangedFiles);
    }

    [Fact]
    public async Task SyncAsync_SkipsInvalidManifest_AndPrunesStaleRemoteFiles()
    {
        Directory.CreateDirectory(_paths.RemoteRuntimeCatalogDirectory);
        string staleFile = Path.Combine(_paths.RemoteRuntimeCatalogDirectory, "stale-runtime.json");
        await File.WriteAllTextAsync(staleFile, "{}");

        const string invalidUrl = "https://raw.githubusercontent.com/manoel0810/LL/main/runtimes-catalog/broken.json";
        string listingPayload = JsonSerializer.Serialize(new[]
        {
            new { type = "file", name = "broken.json", download_url = invalidUrl, size = 20 },
            new { type = "file", name = "../escape.json", download_url = invalidUrl, size = 20 }
        });

        using HttpClient http = new(new StubHttpHandler(req =>
            req.RequestUri!.AbsoluteUri.Contains("/contents/runtimes-catalog", StringComparison.Ordinal)
                ? JsonResponse(listingPayload)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{ invalid json", Encoding.UTF8, "application/json") }));

        JsonRuntimeCatalogService catalog = new(_paths);
        RuntimeCatalogSyncService sync = new(http, _paths, catalog);

        Result<RuntimeCatalogSyncOutcome> result = await sync.SyncAsync();
        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.UpdatedFiles);
        Assert.Contains("broken.json", result.Value.SkippedFiles);
        Assert.Contains("../escape.json", result.Value.SkippedFiles);
        Assert.False(File.Exists(staleFile));
    }

    [Fact]
    public async Task SyncAsync_UserOverride_WinsOverRemoteManifest()
    {
        string larpCityJson = await File.ReadAllTextAsync(Path.Combine(RuntimeTestData.CatalogDirectory, "larpcity.json"));
        string remoteDownJson = larpCityJson.Replace("\"down\": false", "\"down\": true", StringComparison.Ordinal);
        string userUpJson = larpCityJson.Replace("\"down\": true", "\"down\": false", StringComparison.Ordinal);

        Directory.CreateDirectory(_paths.UserRuntimeCatalogDirectory);
        await File.WriteAllTextAsync(Path.Combine(_paths.UserRuntimeCatalogDirectory, "larpcity.json"), userUpJson);

        const string downloadUrl = "https://raw.githubusercontent.com/manoel0810/LL/main/runtimes-catalog/larpcity.json";
        string listingPayload = JsonSerializer.Serialize(new[]
        {
            new { type = "file", name = "larpcity.json", download_url = downloadUrl, size = Encoding.UTF8.GetByteCount(remoteDownJson) }
        });

        using HttpClient http = new(new StubHttpHandler(req =>
            req.RequestUri!.AbsoluteUri.Contains("/contents/runtimes-catalog", StringComparison.Ordinal)
                ? JsonResponse(listingPayload)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(remoteDownJson, Encoding.UTF8, "application/json") }));

        JsonRuntimeCatalogService catalog = new(_paths);
        RuntimeCatalogSyncService sync = new(http, _paths, catalog);

        Result<RuntimeCatalogSyncOutcome> result = await sync.SyncAsync();
        Assert.True(result.IsSuccess);

        RuntimeCatalogLoadReport report = await catalog.GetCatalogAsync();
        RuntimeManifest? larpCity = report.Catalog.Find(RuntimeIds.LarpCity);
        Assert.NotNull(larpCity);
        Assert.False(larpCity!.IsDown);
        Assert.False(larpCity.IsBuiltIn);
    }

    [Fact]
    public async Task SyncAsync_ReturnsFailure_OnHttpError()
    {
        using HttpClient http = new(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        JsonRuntimeCatalogService catalog = new(_paths);
        RuntimeCatalogSyncService sync = new(http, _paths, catalog);

        Result<RuntimeCatalogSyncOutcome> result = await sync.SyncAsync();
        Assert.True(result.IsFailure);
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
