using LL.Core.Common;
using LL.Core.Configuration;
using LL.Infrastructure.Configuration;
using Xunit;

namespace LL.Tests.Infrastructure;

public sealed class FileConfigSerializerTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ll-cfg-test-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task LoadAsync_MissingFile_ReturnsEmptyDocument()
    {
        FileConfigSerializer serializer = new();
        Result<IniDocument> result = await serializer.LoadAsync(Path.Combine(_tempDir, "missing.ini"));

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value.Lines);
    }

    [Fact]
    public async Task SaveAndLoadAsync_PreservesCommentsAndUpdatedValues()
    {
        FileConfigSerializer serializer = new();
        string filePath = Path.Combine(_tempDir, "nested", "options.ini");
        IniDocument doc = IniParser.Parse("; User comment\nstream_budget = default\n").Value;
        doc.SetValue("stream_budget", "4096");
        doc.SetValue("antilag2", "menu");

        Result saveResult = await serializer.SaveAsync(filePath, doc);
        Assert.True(saveResult.IsSuccess);

        Result<IniDocument> loadResult = await serializer.LoadAsync(filePath);
        Assert.True(loadResult.IsSuccess);
        Assert.Equal("4096", loadResult.Value.GetValue("stream_budget"));
        Assert.Equal("menu", loadResult.Value.GetValue("antilag2"));
        Assert.Contains(loadResult.Value.Lines, static l => l.Kind == IniLineKind.Comment && l.RawText == "; User comment");
    }
}
