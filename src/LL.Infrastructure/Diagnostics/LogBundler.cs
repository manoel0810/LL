using System.IO.Compression;
using System.Text;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Infrastructure.System;

namespace LL.Infrastructure.Diagnostics;

/// <summary>
/// Packages logs and INI configuration files into a diagnostic zip while stripping host usernames and home paths.
/// </summary>
public sealed class LogBundler : ILogBundler
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly string[] IniFileNames = ["options.ini", "controls.ini", "bindings.ini", "settings.ini"];
    private readonly WorkspacePaths _paths;

    public LogBundler(WorkspacePaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
    }

    public async Task<Result<string>> CreateSanitizedBundleAsync(
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            return Result<string>.Failure("logs.invalid_output_dir", "Output directory cannot be empty.");
        }

        try
        {
            Directory.CreateDirectory(outputDirectory);

            List<(string SourcePath, string EntryName)> filesToPack = [];
            if (Directory.Exists(_paths.LogsDirectory))
            {
                foreach (string logFile in Directory.EnumerateFiles(_paths.LogsDirectory, "*.log", SearchOption.TopDirectoryOnly))
                {
                    filesToPack.Add((logFile, $"logs/{Path.GetFileName(logFile)}"));
                }
            }

            if (Directory.Exists(_paths.DataDirectory))
            {
                foreach (string iniName in IniFileNames)
                {
                    string candidate = Path.Combine(_paths.DataDirectory, iniName);
                    if (File.Exists(candidate))
                    {
                        filesToPack.Add((candidate, $"data/{iniName}"));
                    }
                }

                string crashLog = Path.Combine(_paths.DataDirectory, "crashes.log");
                if (File.Exists(crashLog))
                {
                    filesToPack.Add((crashLog, "data/crashes.log"));
                }
            }

            // Each installation's own configuration (config/<runtime>/<version>/...).
            if (Directory.Exists(_paths.ConfigRootDirectory))
            {
                foreach (string ini in Directory.EnumerateFiles(_paths.ConfigRootDirectory, "*.ini", SearchOption.AllDirectories))
                {
                    string relative = Path.GetRelativePath(_paths.ConfigRootDirectory, ini).Replace('\\', '/');
                    filesToPack.Add((ini, $"config/{relative}"));
                }
            }

            if (filesToPack.Count == 0)
            {
                return Result<string>.Failure("logs.no_files_found", "No log or configuration files were found to bundle.");
            }

            string userName = Environment.UserName;
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string timestamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss");
            string zipPath = Path.Combine(outputDirectory, $"ll-logs-{timestamp}.zip");

            await using FileStream fs = File.Create(zipPath);
            using ZipArchive archive = new(fs, ZipArchiveMode.Create, leaveOpen: false);

            foreach ((string sourcePath, string entryName) in filesToPack)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string raw = await File.ReadAllTextAsync(sourcePath, Utf8NoBom, cancellationToken).ConfigureAwait(false);
                string sanitized = SanitizeText(raw, userName, userProfile);

                ZipArchiveEntry entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                await using Stream entryStream = entry.Open();
                await using StreamWriter writer = new(entryStream, Utf8NoBom, leaveOpen: false);
                await writer.WriteAsync(sanitized.AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            return Result<string>.Success(zipPath);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result<string>.Failure("logs.bundle_failed", ex.Message);
        }
    }

    public static string SanitizeText(string content, string? userName, string? userProfilePath)
    {
        if (string.IsNullOrEmpty(content))
        {
            return string.Empty;
        }

        string result = content;

        if (!string.IsNullOrWhiteSpace(userProfilePath))
        {
            string normalizedForward = userProfilePath.Replace('\\', '/');
            string normalizedBackward = userProfilePath.Replace('/', '\\');

            result = result.Replace(userProfilePath, "<HOME>", StringComparison.OrdinalIgnoreCase);
            result = result.Replace(normalizedForward, "<HOME>", StringComparison.OrdinalIgnoreCase);
            result = result.Replace(normalizedBackward, "<HOME>", StringComparison.OrdinalIgnoreCase);
        }

        if (!string.IsNullOrWhiteSpace(userName))
        {
            result = result.Replace(userName, "<USER>", StringComparison.OrdinalIgnoreCase);
        }

        return result;
    }
}
