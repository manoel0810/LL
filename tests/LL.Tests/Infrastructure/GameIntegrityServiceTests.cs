using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Security;
using LL.Infrastructure.Configuration;
using LL.Infrastructure.Security;
using LL.Infrastructure.System;
using LL.Infrastructure.Updates;
using Xunit;

namespace LL.Tests.Infrastructure;

public sealed class GameIntegrityServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ll-integrity-test-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task VerifyAsync_AllValidFiles_Reports100PercentAndZeroMismatches()
    {
        string gameDir = Path.Combine(_tempDir, "game");
        Directory.CreateDirectory(Path.Combine(gameDir, "data"));
        byte[] exeBytes = Encoding.UTF8.GetBytes("exe-bytes");
        byte[] rpfBytes = Encoding.UTF8.GetBytes("rpf-content-123");
        await File.WriteAllBytesAsync(Path.Combine(gameDir, "game_scarlett_master.exe"), exeBytes);
        await File.WriteAllBytesAsync(Path.Combine(gameDir, "data", "common.rpf"), rpfBytes);

        WorkspacePaths paths = new(_tempDir, _tempDir);
        await WriteManifestAsync(paths.BundledGameIntegrityManifestFilePath,
        [
            ("game_scarlett_master.exe", exeBytes),
            ("data/common.rpf", rpfBytes)
        ]);

        GameIntegrityService service = new(paths, new Sha256FileHasher());
        List<double> percentages = [];
        SyncProgress<GameIntegrityProgress> progress = new(p => percentages.Add(p.Percentage));

        Result<GameIntegrityReport> result = await service.VerifyAsync(
            Path.Combine(gameDir, "game_scarlett_master.exe"),
            progress);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.True(result.Value.IsValid);
        Assert.Equal(2, result.Value.TotalFiles);
        Assert.Equal(2, result.Value.VerifiedFiles);
        Assert.Empty(result.Value.Mismatches);
        Assert.Contains(100.0, percentages);
    }

    [Fact]
    public async Task VerifyAsync_DetectsMissingSizeAndHashMismatches()
    {
        string gameDir = Path.Combine(_tempDir, "game");
        Directory.CreateDirectory(gameDir);
        byte[] okBytes = Encoding.UTF8.GetBytes("ok");
        byte[] expectedSizeBytes = Encoding.UTF8.GetBytes("expected-size");
        byte[] expectedHashBytes = Encoding.UTF8.GetBytes("good");
        byte[] actualBadHashBytes = Encoding.UTF8.GetBytes("bad!");

        await File.WriteAllBytesAsync(Path.Combine(gameDir, "ok.dll"), okBytes);
        await File.WriteAllBytesAsync(Path.Combine(gameDir, "wrong-size.rpf"), Encoding.UTF8.GetBytes("short"));
        await File.WriteAllBytesAsync(Path.Combine(gameDir, "wrong-hash.rpf"), actualBadHashBytes);

        WorkspacePaths paths = new(_tempDir, _tempDir);
        await WriteManifestAsync(paths.BundledGameIntegrityManifestFilePath,
        [
            ("ok.dll", okBytes),
            ("missing.rpf", Encoding.UTF8.GetBytes("missing")),
            ("wrong-size.rpf", expectedSizeBytes),
            ("wrong-hash.rpf", expectedHashBytes)
        ]);

        GameIntegrityService service = new(paths, new Sha256FileHasher());
        Result<GameIntegrityReport> result = await service.VerifyAsync(gameDir);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.IsValid);
        Assert.Equal(4, result.Value.TotalFiles);
        Assert.Equal(1, result.Value.VerifiedFiles);
        Assert.Collection(
            result.Value.Mismatches,
            m => Assert.Equal(("missing.rpf", GameFileIssueKind.Missing), (m.RelativePath, m.Kind)),
            m => Assert.Equal(("wrong-size.rpf", GameFileIssueKind.SizeMismatch), (m.RelativePath, m.Kind)),
            m => Assert.Equal(("wrong-hash.rpf", GameFileIssueKind.HashMismatch), (m.RelativePath, m.Kind)));
    }

    [Fact]
    public async Task UserSettingsStore_PersistsLastGameIntegrityReport()
    {
        WorkspacePaths paths = new(_tempDir, _tempDir);
        JsonUserSettingsStore store = new(paths);
        GameIntegrityReport report = new(
            new DateTimeOffset(2026, 12, 15, 22, 45, 0, TimeSpan.Zero),
            @"A:\GTA6",
            109,
            108,
            [new GameFileMismatch("anim.rpf", GameFileIssueKind.HashMismatch, 100, 100, "aaa", "bbb")]);

        Assert.True((await store.SaveAsync(UserSettings.Default with { LastGameIntegrityReport = report })).IsSuccess);

        Result<UserSettings> loaded = await store.LoadAsync();
        Assert.True(loaded.IsSuccess);
        Assert.NotNull(loaded.Value.LastGameIntegrityReport);
        Assert.False(loaded.Value.LastGameIntegrityReport!.IsValid);
        Assert.Equal("anim.rpf", Assert.Single(loaded.Value.LastGameIntegrityReport.Mismatches).RelativePath);
    }

    [Fact]
    public async Task BundledGameIntegrityManifest_ParsesCleanly()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        WorkspacePaths paths = new(repoRoot, _tempDir);
        GameIntegrityService service = new(paths, new Sha256FileHasher());

        Result<GameIntegrityManifest> manifest = await service.LoadManifestAsync();

        Assert.True(manifest.IsSuccess, manifest.Error?.Message);
        Assert.True(manifest.Value.TotalFiles > 0);
        Assert.All(manifest.Value.Files, static f => Assert.Equal(64, f.Sha256.Length));
    }

    private static Task WriteManifestAsync(string path, IEnumerable<(string RelPath, byte[] Content)> entries)
    {
        var files = entries.Select(e => new
        {
            relativePath = e.RelPath,
            name = Path.GetFileName(e.RelPath),
            extension = Path.GetExtension(e.RelPath).ToLowerInvariant(),
            sizeBytes = (long)e.Content.Length,
            sha256 = Convert.ToHexStringLower(SHA256.HashData(e.Content))
        }).ToArray();

        string json = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            generatedAtUtc = DateTimeOffset.UtcNow,
            sourceFolderName = "game",
            totalFiles = files.Length,
            totalSizeBytes = files.Sum(f => f.sizeBytes),
            files
        });
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return File.WriteAllTextAsync(path, json, Encoding.UTF8);
    }

    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }
}
