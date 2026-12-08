using System.IO.Compression;
using LL.Core.Common;
using LL.Core.Saves;
using LL.Infrastructure.Saves;
using LL.Infrastructure.System;
using Xunit;

namespace LL.Tests.Saves;

public sealed class ZipSaveBackupServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ll-saves-test-{Guid.NewGuid():N}");
    private readonly WorkspacePaths _paths;
    private readonly string _data;

    public ZipSaveBackupServiceTests()
    {
        _paths = new WorkspacePaths(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        _data = Path.Combine(_tempDir, "larp", "data");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("7952987A/saves/0009000000000001", true)]
    [InlineData(@"7952987A\settings.ini", true)]
    [InlineData("7952987A/storage/cloudpers/a.bin", true)]
    [InlineData("7952987A/temp/telemetrycache.dat", false)]
    [InlineData("cache/shaders.bin", false)]
    [InlineData("options.ini", false)]
    [InlineData("7952987A/../evil.txt", false)]
    [InlineData("", false)]
    public void Policy_ShouldInclude_KeepsTitleStateOnly(string path, bool expected) =>
        Assert.Equal(expected, SaveBackupPolicy.ShouldInclude(path));

    [Fact]
    public async Task CreateListRestoreDelete_RoundTripsSavesAndKeepsShaderCache()
    {
        await WriteAsync("7952987A/saves/slot1", "progress-v1");
        await WriteAsync("7952987A/settings.ini", "fov=90");
        await WriteAsync("7952987A/temp/telemetrycache.dat", "junk");
        await WriteAsync("cache/pipelines.bin", "shader-cache");
        await WriteAsync("options.ini", "frame_rate = 60");
        ZipSaveBackupService service = new(_paths);

        Result<SaveBackupInfo> created = await service.CreateAsync(_data, "larp-amd-fix-4.2", SaveBackupKind.Manual);

        Assert.True(created.IsSuccess);
        Assert.Equal(2, created.Value.FileCount);
        Assert.StartsWith(_paths.SaveBackupsDirectory, created.Value.FilePath, StringComparison.OrdinalIgnoreCase);
        using (ZipArchive zip = ZipFile.OpenRead(created.Value.FilePath))
        {
            Assert.Equal(
                ["7952987A/saves/slot1", "7952987A/settings.ini", SaveBackupPolicy.ManifestEntryName],
                zip.Entries.Select(static e => e.FullName).Order(StringComparer.Ordinal));
        }

        // Play on: saves change, a new title folder appears.
        await WriteAsync("7952987A/saves/slot1", "progress-v2");
        await WriteAsync("7952987A/saves/slot2", "new-slot");
        await WriteAsync("ABCDEF01/saves/x", "other-title");

        Result restored = await service.RestoreAsync(created.Value.FilePath, _data);

        Assert.True(restored.IsSuccess);
        Assert.Equal("progress-v1", await ReadAsync("7952987A/saves/slot1"));
        Assert.False(File.Exists(Path.Combine(_data, "7952987A", "saves", "slot2")));
        Assert.False(Directory.Exists(Path.Combine(_data, "ABCDEF01")));
        Assert.Equal("shader-cache", await ReadAsync("cache/pipelines.bin"));
        Assert.Equal("frame_rate = 60", await ReadAsync("options.ini"));
        Assert.Empty(Directory.EnumerateDirectories(Path.GetDirectoryName(_data)!, ".ll-restore-*"));

        SaveBackupInfo listed = Assert.Single((await service.ListAsync()).Value);
        Assert.Equal("larp-amd-fix-4.2", listed.InstallationName);
        Assert.Equal(SaveBackupKind.Manual, listed.Kind);

        Assert.True((await service.DeleteAsync(listed.FilePath)).IsSuccess);
        Assert.Empty((await service.ListAsync()).Value);
    }

    [Fact]
    public async Task CreateAsync_NoSaves_FailsWithNothingToSave()
    {
        await WriteAsync("cache/pipelines.bin", "shader-cache");

        Result<SaveBackupInfo> created = await new ZipSaveBackupService(_paths).CreateAsync(_data, "x", SaveBackupKind.Manual);

        Assert.True(created.IsFailure);
        Assert.Equal("backup.nothing_to_save", created.Error?.Code);
    }

    [Fact]
    public async Task RestoreAsync_MaliciousEntry_IsRejectedAndSavesUntouched()
    {
        await WriteAsync("7952987A/saves/slot1", "current");
        Directory.CreateDirectory(_paths.SaveBackupsDirectory);
        string evil = Path.Combine(_paths.SaveBackupsDirectory, "evil.zip");
        using (ZipArchive zip = ZipFile.Open(evil, ZipArchiveMode.Create))
        {
            zip.CreateEntry(SaveBackupPolicy.ManifestEntryName);
            await using StreamWriter writer = new(zip.CreateEntry("7952987A/../../escape.txt").Open());
            await writer.WriteAsync("pwned");
        }

        Result restored = await new ZipSaveBackupService(_paths).RestoreAsync(evil, _data);

        Assert.True(restored.IsFailure);
        Assert.Equal("backup.invalid", restored.Error?.Code);
        Assert.Equal("current", await ReadAsync("7952987A/saves/slot1"));
        Assert.False(File.Exists(Path.Combine(_tempDir, "larp", "escape.txt")));
    }

    [Fact]
    public async Task RestoreAndDelete_FileOutsideBackupFolder_AreRefused()
    {
        string outside = Path.Combine(_tempDir, "elsewhere.zip");
        Directory.CreateDirectory(_tempDir);
        await File.WriteAllTextAsync(outside, "x");
        ZipSaveBackupService service = new(_paths);

        Assert.Equal("backup.not_found", (await service.RestoreAsync(outside, _data)).Error?.Code);
        Assert.Equal("backup.not_found", (await service.DeleteAsync(outside)).Error?.Code);
        Assert.True(File.Exists(outside));
    }

    private async Task WriteAsync(string relative, string content)
    {
        string path = Path.Combine(_data, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content);
    }

    private Task<string> ReadAsync(string relative) => File.ReadAllTextAsync(Path.Combine(_data, relative));
}
