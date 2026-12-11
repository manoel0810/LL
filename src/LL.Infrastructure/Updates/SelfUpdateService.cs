using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Updates;
using LL.Infrastructure.System;

namespace LL.Infrastructure.Updates;

public sealed record SelfUpdateRepositoryOptions(string Owner = "manoel0810", string Repository = "LL");

/// <summary>
/// Checks GitHub Releases for LL updates, matches the host OS/architecture asset,
/// verifies SHA-256 checksums, stages the package, and hands the file swap to a detached helper
/// that runs after LL exits and relaunches it.
/// </summary>
public sealed class SelfUpdateService : ISelfUpdateService
{
    private readonly IGitHubReleaseClient _releaseClient;
    private readonly WorkspacePaths _paths;
    private readonly SelfUpdateRepositoryOptions _options;

    public SelfUpdateService(
        IGitHubReleaseClient releaseClient,
        WorkspacePaths paths,
        SelfUpdateRepositoryOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(releaseClient);
        ArgumentNullException.ThrowIfNull(paths);

        _releaseClient = releaseClient;
        _paths = paths;
        _options = options ?? new SelfUpdateRepositoryOptions();
    }

    public async Task<Result<LarpReleaseInfo?>> CheckForUpdateAsync(
        Version currentVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(currentVersion);

        Result<IReadOnlyList<LarpReleaseInfo>> releasesResult = await _releaseClient
            .FetchReleasesAsync(_options.Owner, _options.Repository, cancellationToken)
            .ConfigureAwait(false);

        if (releasesResult.IsFailure)
        {
            return Result<LarpReleaseInfo?>.Failure(releasesResult.Error!);
        }

        foreach (LarpReleaseInfo release in releasesResult.Value)
        {
            if (release.IsPrerelease)
            {
                continue;
            }

            if (TryParseReleaseVersion(release.TagName, out Version? candidate) && candidate > currentVersion)
            {
                return Result<LarpReleaseInfo?>.Success(release);
            }
        }

        return Result<LarpReleaseInfo?>.Success(null);
    }

    public async Task<Result<string>> StageUpdateAsync(
        LarpReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);

        // No point downloading ~110 MB that could not be installed here.
        if (Environment.ProcessPath is { } runningExe
            && EnsurePublishedBuild(Path.GetFullPath(_paths.AppBaseDirectory), Path.GetFileName(runningExe)) is { IsFailure: true } devBuild)
        {
            return Result<string>.Failure(devBuild.Error!);
        }

        string ridToken = ResolveCurrentRidToken();
        ReleaseAssetInfo? asset = MatchPlatformAsset(release.Assets, ridToken);

        if (asset is null)
        {
            return Result<string>.Failure(
                "self_update.asset_not_found",
                $"No release package found for platform '{ridToken}' in release '{release.TagName}'.");
        }

        if (!asset.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return Result<string>.Failure(
                "self_update.unsupported_package",
                $"Release package '{asset.Name}' is not a .zip archive.");
        }

        string stageRoot = Path.Combine(_paths.SelfUpdateStagingDirectory, SanitizeTag(release.TagName));
        string packagePath = Path.Combine(stageRoot, asset.Name);
        string unpackedDir = Path.Combine(stageRoot, "unpacked");

        try
        {
            // Older staged packages are never applied once a newer one is staged.
            if (Directory.Exists(_paths.SelfUpdateStagingDirectory))
            {
                Directory.Delete(_paths.SelfUpdateStagingDirectory, recursive: true);
            }

            Directory.CreateDirectory(stageRoot);

            Result downloadResult = await _releaseClient.DownloadFileAsync(
                asset.DownloadUrl,
                packagePath,
                progress,
                cancellationToken).ConfigureAwait(false);

            if (downloadResult.IsFailure)
            {
                return Result<string>.Failure(downloadResult.Error!);
            }

            string? expectedSha = asset.Sha256Digest;
            if (string.IsNullOrWhiteSpace(expectedSha))
            {
                ReleaseAssetInfo? shaAsset = release.Assets.FirstOrDefault(a =>
                    a.Name.Equals($"{asset.Name}.sha256", StringComparison.OrdinalIgnoreCase));
                if (shaAsset is not null)
                {
                    Result<string> shaRes = await _releaseClient.DownloadTextAsync(shaAsset.DownloadUrl, cancellationToken).ConfigureAwait(false);
                    if (shaRes.IsSuccess)
                    {
                        expectedSha = shaRes.Value.Trim().Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(expectedSha))
            {
                return Result<string>.Failure(
                    "self_update.checksum_missing",
                    $"Release '{release.TagName}' has no SHA-256 checksum for '{asset.Name}'.");
            }

            Result verify = await Sha256Verifier.VerifyFileAsync(packagePath, expectedSha, cancellationToken).ConfigureAwait(false);
            if (verify.IsFailure)
            {
                return Result<string>.Failure(verify.Error!);
            }

            LarpUpdateService.ExtractZipSafely(packagePath, unpackedDir);
            return Result<string>.Success(ResolvePayloadRoot(unpackedDir));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result<string>.Failure("self_update.stage_failed", ex.Message);
        }
    }

    public Result LaunchInstaller(string stagedPayloadDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagedPayloadDirectory);

        string? processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath))
        {
            return Result.Failure("self_update.unknown_executable", "Could not resolve the running LL executable.");
        }

        string entryFileName = Path.GetFileName(processPath);
        string installDir = Path.GetFullPath(_paths.AppBaseDirectory);

        Result preflight = ValidateInstall(stagedPayloadDirectory, installDir, entryFileName);
        if (preflight.IsFailure)
        {
            return preflight;
        }

        try
        {
            Directory.CreateDirectory(_paths.LogsDirectory);
            string logPath = Path.Combine(_paths.LogsDirectory, "self-update.log");
            int processId = Environment.ProcessId;
            ProcessStartInfo startInfo;

            if (OperatingSystem.IsWindows())
            {
                string scriptPath = Path.Combine(_paths.SelfUpdateStagingDirectory, "apply-update.ps1");
                File.WriteAllText(
                    scriptPath,
                    BuildWindowsInstallerScript(processId, stagedPayloadDirectory, installDir, entryFileName, logPath),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

                startInfo = new ProcessStartInfo("powershell.exe")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = _paths.SelfUpdateStagingDirectory
                };
                foreach (string arg in (string[])["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", scriptPath])
                {
                    startInfo.ArgumentList.Add(arg);
                }
            }
            else
            {
                string scriptPath = Path.Combine(_paths.SelfUpdateStagingDirectory, "apply-update.sh");
                File.WriteAllText(
                    scriptPath,
                    BuildUnixInstallerScript(processId, stagedPayloadDirectory, installDir, entryFileName, logPath).ReplaceLineEndings("\n"),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

                startInfo = new ProcessStartInfo("/bin/sh")
                {
                    UseShellExecute = false,
                    WorkingDirectory = _paths.SelfUpdateStagingDirectory
                };
                startInfo.ArgumentList.Add(scriptPath);
            }

            using Process? helper = Process.Start(startInfo);
            return helper is null
                ? Result.Failure("self_update.launch_failed", "Could not start the update helper.")
                : Result.Success();
        }
        catch (Exception ex)
        {
            return Result.Failure("self_update.launch_failed", ex.Message);
        }
    }

    /// <summary>Checks that the staged payload can replace the running install before LL shuts down.</summary>
    /// <summary>
    /// The release zips are self-contained (they carry .NET: <c>hostfxr</c>, <c>coreclr</c>, and a runtimeconfig with
    /// <c>includedFrameworks</c>). A <c>dotnet build</c> output is framework-dependent. Copying a release over a build
    /// output leaves a mix that the next build turns into "You must install .NET", so self-update only runs from a
    /// published (self-contained) LL. Without a runtimeconfig (single-file publish) the folder counts as published.
    /// </summary>
    public static Result EnsurePublishedBuild(string installDirectory, string entryFileName)
    {
        string runtimeConfig = Path.Combine(installDirectory, Path.GetFileNameWithoutExtension(entryFileName) + ".runtimeconfig.json");
        try
        {
            if (!File.Exists(runtimeConfig) || File.ReadAllText(runtimeConfig).Contains("\"includedFrameworks\"", StringComparison.Ordinal))
            {
                return Result.Success();
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return Result.Success(); // unreadable: let the write probe decide
        }

        return Result.Failure(
            "self_update.dev_build",
            $"LL is running from a development build in '{installDirectory}' (it uses the .NET installed on this PC). Update it with git and dotnet build, or use a release package from GitHub.");
    }

    public static Result ValidateInstall(string payloadDirectory, string installDirectory, string entryFileName)
    {
        Result published = EnsurePublishedBuild(installDirectory, entryFileName);
        if (published.IsFailure)
        {
            return published;
        }

        if (!File.Exists(Path.Combine(payloadDirectory, entryFileName)))
        {
            return Result.Failure(
                "self_update.payload_mismatch",
                $"The update package does not contain '{entryFileName}'. Self-update only works from a published LL build.");
        }

        try
        {
            string probe = Path.Combine(installDirectory, $".ll-write-probe-{Guid.NewGuid():N}");
            using (File.Create(probe, 1, FileOptions.DeleteOnClose))
            {
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return Result.Failure(
                "self_update.install_dir_readonly",
                $"LL cannot write to its install folder '{installDirectory}'. Move LL to a writable folder or update it manually.");
        }

        return Result.Success();
    }

    public static string BuildWindowsInstallerScript(int processId, string source, string destination, string entryFileName, string logPath)
    {
        static string Q(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

        return $$"""
            $ErrorActionPreference = 'Continue'
            $log = {{Q(logPath)}}
            $src = {{Q(source)}}
            $dst = {{Q(destination)}}
            $exe = Join-Path $dst {{Q(entryFileName)}}
            function Write-Log([string]$m) { Add-Content -LiteralPath $log -Value ("[{0:u}] {1}" -f (Get-Date), $m) }
            Write-Log "Waiting for LL (PID {{processId}}) to exit."
            Wait-Process -Id {{processId}} -Timeout 120 -ErrorAction SilentlyContinue
            Start-Sleep -Milliseconds 500
            Write-Log "Copying '$src' -> '$dst'."
            & robocopy.exe $src $dst /E /IS /IT /R:20 /W:1 /NP /NFL /NDL /NJH /NJS | Out-Null
            $rc = $LASTEXITCODE
            if ($rc -ge 8) { Write-Log "robocopy failed with exit code $rc; LL was not fully updated." } else { Write-Log "Update applied (robocopy $rc)." }
            Start-Process -FilePath $exe -WorkingDirectory $dst
            """;
    }

    public static string BuildUnixInstallerScript(int processId, string source, string destination, string entryFileName, string logPath)
    {
        static string Q(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

        return $$"""
            #!/bin/sh
            LOG={{Q(logPath)}}
            SRC={{Q(source)}}
            DST={{Q(destination)}}
            EXE="$DST"/{{Q(entryFileName)}}
            echo "[$(date -u)] Waiting for LL (PID {{processId}}) to exit." >>"$LOG"
            i=0
            while kill -0 {{processId}} 2>/dev/null && [ "$i" -lt 240 ]; do sleep 0.5; i=$((i+1)); done
            if cp -Rf "$SRC"/. "$DST"/ >>"$LOG" 2>&1; then echo "[$(date -u)] Update applied." >>"$LOG"; else echo "[$(date -u)] Copy failed; LL was not fully updated." >>"$LOG"; fi
            chmod +x "$EXE" 2>/dev/null
            nohup "$EXE" >/dev/null 2>&1 &
            """;
    }

    /// <summary>Release zips wrap the build in a single top-level folder; unwrap it.</summary>
    public static string ResolvePayloadRoot(string unpackedDirectory)
    {
        string current = unpackedDirectory;
        while (Directory.GetFiles(current).Length == 0 && Directory.GetDirectories(current) is [string onlyChild])
        {
            current = onlyChild;
        }

        return current;
    }

    private static string SanitizeTag(string tagName)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string safe = new(tagName.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray());
        return safe is "" or "." or ".." ? "_" : safe;
    }

    public static ReleaseAssetInfo? MatchPlatformAsset(IReadOnlyList<ReleaseAssetInfo> assets, string ridToken)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentException.ThrowIfNullOrWhiteSpace(ridToken);

        return assets.FirstOrDefault(a =>
            a.Name.Contains(ridToken, StringComparison.OrdinalIgnoreCase) &&
            !a.Name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase));
    }

    public static string ResolveCurrentRidToken()
    {
        string os = OperatingSystem.IsWindows()
            ? "win"
            : OperatingSystem.IsMacOS()
                ? "osx"
                : "linux";

        string arch = RuntimeInformation.OSArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            _ => "x64"
        };

        return $"{os}-{arch}";
    }

    public static bool TryParseReleaseVersion(string? tagName, out Version? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(tagName))
        {
            return false;
        }

        string cleaned = tagName.Trim().TrimStart('v', 'V');
        int dashIndex = cleaned.IndexOf('-');
        if (dashIndex > 0)
        {
            cleaned = cleaned[..dashIndex];
        }

        return Version.TryParse(cleaned, out version);
    }
}
