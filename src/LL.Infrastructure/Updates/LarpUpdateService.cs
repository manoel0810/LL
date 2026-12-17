using System.IO.Compression;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Runtimes;
using LL.Core.Updates;
using LL.Infrastructure.System;

namespace LL.Infrastructure.Updates;

public sealed record LarpRepositoryOptions(string Owner = "iceboerg00", string Repository = "larp-amd");

/// <summary>
/// Downloads, verifies, and extracts runtime packages into versioned directories without touching <c>data/</c>.
/// The tag-only methods are the legacy <c>larp-amd</c> flow (<c>runtimes/larp/&lt;tag&gt;/</c>); the runtime-aware ones
/// serve every catalog runtime with FULL and UPDATE packages.
/// </summary>
public sealed class LarpUpdateService : ILarpUpdateService
{
    private readonly IGitHubReleaseClient _releaseClient;
    private readonly ILarpRuntimeManager _runtimeManager;
    private readonly WorkspacePaths _paths;
    private readonly LarpRepositoryOptions _options;
    private readonly RuntimeAdapterRegistry _adapters;

    public LarpUpdateService(
        IGitHubReleaseClient releaseClient,
        ILarpRuntimeManager runtimeManager,
        WorkspacePaths paths,
        LarpRepositoryOptions? options = null,
        RuntimeAdapterRegistry? adapters = null,
        RuntimePackageSetup? setup = null)
    {
        ArgumentNullException.ThrowIfNull(releaseClient);
        ArgumentNullException.ThrowIfNull(runtimeManager);
        ArgumentNullException.ThrowIfNull(paths);

        _releaseClient = releaseClient;
        _runtimeManager = runtimeManager;
        _paths = paths;
        _options = options ?? new LarpRepositoryOptions();
        _adapters = adapters ?? RuntimeAdapterRegistry.CreateDefault();
        _setup = setup;
    }

    private readonly RuntimePackageSetup? _setup;

    public Task<Result<IReadOnlyList<LarpReleaseInfo>>> FetchReleasesAsync(CancellationToken cancellationToken = default) =>
        _releaseClient.FetchReleasesAsync(_options.Owner, _options.Repository, cancellationToken);

    public async Task<Result<IReadOnlyList<LarpReleaseInfo>>> FetchReleasesAsync(
        RuntimeManifest runtime,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(runtime);

        RuntimeSource source = runtime.Source;
        Result<IReadOnlyList<LarpReleaseInfo>> fetched = source is { Kind: RuntimeSourceKind.Forgejo, BaseUrl: { } baseUrl }
            ? await _releaseClient.FetchForgejoReleasesAsync(baseUrl, source.Owner, source.Repository, cancellationToken).ConfigureAwait(false)
            : await _releaseClient.FetchReleasesAsync(source.Owner, source.Repository, cancellationToken).ConfigureAwait(false);

        return fetched.IsFailure
            ? fetched
            : Result<IReadOnlyList<LarpReleaseInfo>>.Success([.. fetched.Value.Select(r => r with { RuntimeId = runtime.Id })]);
    }

    public async Task<Result<string>> InstallReleaseAsync(
        LarpReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);

        ReleaseAssetInfo? archiveAsset = release.Assets.FirstOrDefault(
            static a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

        if (archiveAsset is null)
        {
            return Result<string>.Failure(
                "update.no_zip_asset",
                $"Release '{release.TagName}' does not contain a downloadable .zip archive.");
        }

        string stagingDir = Path.Combine(_paths.StagingDirectory, Guid.NewGuid().ToString("N"));
        string zipPath = Path.Combine(stagingDir, archiveAsset.Name);
        string extractDir = Path.Combine(stagingDir, "extracted");

        try
        {
            Directory.CreateDirectory(stagingDir);

            Result downloadResult = await _releaseClient.DownloadFileAsync(
                archiveAsset.DownloadUrl,
                zipPath,
                progress,
                cancellationToken).ConfigureAwait(false);

            if (downloadResult.IsFailure)
            {
                return Result<string>.Failure(downloadResult.Error!);
            }

            string? expectedSha = await ResolveExpectedSha256Async(release, archiveAsset, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(expectedSha))
            {
                Result verifyResult = await Sha256Verifier.VerifyFileAsync(zipPath, expectedSha, cancellationToken).ConfigureAwait(false);
                if (verifyResult.IsFailure)
                {
                    return Result<string>.Failure(verifyResult.Error!);
                }
            }

            ExtractZipSafely(zipPath, extractDir);

            // Preserve persistent user data/ outside versioned runtime folders:
            // if a release ships a default empty data/ template, ignore/exclude replacing user data.
            string targetRuntimeDir = _paths.GetRuntimeDirectory(release.TagName);
            Directory.CreateDirectory(_paths.RuntimesDirectory);
            Directory.CreateDirectory(_paths.DataDirectory);

            if (Directory.Exists(targetRuntimeDir))
            {
                Directory.Delete(targetRuntimeDir, recursive: true);
            }

            string contentRoot = ResolveExtractedContentRoot(extractDir);
            Directory.Move(contentRoot, targetRuntimeDir);

            Result activateResult = await _runtimeManager.ActivateTagAsync(release.TagName, cancellationToken).ConfigureAwait(false);
            if (activateResult.IsFailure)
            {
                return Result<string>.Failure(activateResult.Error!);
            }

            return Result<string>.Success(targetRuntimeDir);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result<string>.Failure("update.install_failed", ex.Message);
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
        }
    }

    public async Task<Result<RuntimeInstallOutcome>> InstallReleaseAsync(
        RuntimeInstallRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        RuntimeManifest runtime = request.Runtime;
        RuntimeChannelSpec channel = request.Channel;

        if (runtime.FindChannel(channel.Id) is null)
        {
            return Result<RuntimeInstallOutcome>.Failure(
                "runtime.unknown_channel",
                $"Channel '{channel.Id}' is not part of runtime '{runtime.Id}'.");
        }

        Result<RuntimeAssetSelection> selected = _adapters.Resolve(runtime).SelectAssets(runtime, channel, request.Release, request.Mode);
        if (selected.IsFailure)
        {
            return Result<RuntimeInstallOutcome>.Failure(selected.Error!);
        }

        LocalLarpInstallation? baseInstallation = null;
        if (request.Mode == RuntimeInstallMode.IncrementalUpdate)
        {
            Result<LocalLarpInstallation> baseResult = await ResolveUpdateBaseAsync(request, cancellationToken).ConfigureAwait(false);
            if (baseResult.IsFailure)
            {
                return Result<RuntimeInstallOutcome>.Failure(baseResult.Error!);
            }

            baseInstallation = baseResult.Value;
        }
        else if (request.ReplaceBaseInstallation && !string.IsNullOrWhiteSpace(request.BaseInstallationId))
        {
            Result<LocalLarpInstallation> baseResult = await ResolveUpdateBaseAsync(request, cancellationToken).ConfigureAwait(false);
            if (baseResult.IsSuccess && baseResult.Value.IsManaged)
            {
                baseInstallation = baseResult.Value;
            }
        }

        ReleaseAssetInfo package = selected.Value.Package;
        string stagingDir = Path.Combine(_paths.StagingDirectory, Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(stagingDir);

            // The expected digest is settled before the (large) download: no agreed SHA-256, no install.
            Result<string> expected = await ResolveVerifiedDigestAsync(request.Release, package, selected.Value.ChecksumAsset, cancellationToken).ConfigureAwait(false);
            if (expected.IsFailure)
            {
                return Result<RuntimeInstallOutcome>.Failure(expected.Error!);
            }

            string zipPath = Path.Combine(stagingDir, ManagedInstallationIds.ToSegment(package.Name));
            Result download = await DownloadPackageAsync(selected.Value, zipPath, progress, cancellationToken).ConfigureAwait(false);
            if (download.IsFailure)
            {
                return Result<RuntimeInstallOutcome>.Failure(download.Error!);
            }

            Result verify = await Sha256Verifier.VerifyFileAsync(zipPath, expected.Value, cancellationToken).ConfigureAwait(false);
            if (verify.IsFailure)
            {
                return Result<RuntimeInstallOutcome>.Failure(verify.Error!);
            }

            string extractDir = Path.Combine(stagingDir, "extracted");
            Result unpacked = UnpackPackage(zipPath, package.Name, extractDir);
            if (unpacked.IsFailure)
            {
                return Result<RuntimeInstallOutcome>.Failure(unpacked.Error!);
            }

            string? payloadRoot = ResolvePackageRoot(extractDir, runtime.PackageLayout.ExecutableRelativePaths);
            if (payloadRoot is null)
            {
                return Result<RuntimeInstallOutcome>.Failure(
                    "runtime.package_invalid",
                    $"'{package.Name}' does not contain {string.Join(" or ", runtime.PackageLayout.ExecutableRelativePaths)}.");
            }

            RuntimeInstallMarker marker = new(
                runtime.Id,
                channel.Id,
                request.Release.TagName,
                request.Mode,
                DateTimeOffset.UtcNow,
                package.Name,
                expected.Value,
                baseInstallation?.Id);

            LocalLarpInstallation? updateBaseForInstall = request.Mode == RuntimeInstallMode.IncrementalUpdate ? baseInstallation : null;
            Result<string> installed = updateBaseForInstall is { IsManaged: false }
                ? ApplyInPlace(payloadRoot, updateBaseForInstall, runtime.PackageLayout, stagingDir)
                : await InstallManagedAsync(payloadRoot, runtime, channel, updateBaseForInstall, marker, stagingDir, request.ReplaceBaseInstallation, cancellationToken).ConfigureAwait(false);
            if (installed.IsFailure)
            {
                return Result<RuntimeInstallOutcome>.Failure(installed.Error!);
            }

            // A package that fetches part of itself (VODKA: Direct3D 12 Agility SDK, DLSS...) finishes before it is
            // activated; a new folder whose setup failed is removed so nothing half-installed is left behind.
            if (_setup is not null
                && baseInstallation is not { IsManaged: false }
                && _paths.GetManagedInstallationDirectory(installed.Value) is { } installedRoot)
            {
                Result setupResult = await _setup.EnsureAsync(installedRoot, runtime.PackageLayout, request.SetupOutput, cancellationToken).ConfigureAwait(false);
                if (setupResult.IsFailure)
                {
                    TryDeleteDirectory(installedRoot);
                    return Result<RuntimeInstallOutcome>.Failure(setupResult.Error!);
                }
            }

            Result activated = await _runtimeManager.ActivateTagAsync(installed.Value, cancellationToken).ConfigureAwait(false);
            if (activated.IsFailure)
            {
                return Result<RuntimeInstallOutcome>.Failure(activated.Error!);
            }

            // FULL + overwrite: remove the replaced managed version only after the new one is installed and active.
            if (request.Mode == RuntimeInstallMode.Full
                && request.ReplaceBaseInstallation
                && baseInstallation is { IsManaged: true }
                && !string.Equals(baseInstallation.Id, installed.Value, StringComparison.OrdinalIgnoreCase))
            {
                await _runtimeManager.DeleteInstallationAsync(baseInstallation.Id, deleteData: false, cancellationToken).ConfigureAwait(false);
            }

            Result<IReadOnlyList<LocalLarpInstallation>> all = await _runtimeManager.GetInstallationsAsync(cancellationToken).ConfigureAwait(false);
            LocalLarpInstallation? installation = all.IsSuccess
                ? all.Value.FirstOrDefault(i => string.Equals(i.Id, installed.Value, StringComparison.OrdinalIgnoreCase))
                : null;

            return installation is null
                ? Result<RuntimeInstallOutcome>.Failure("runtime.install_failed", $"Installation '{installed.Value}' is not listed after installing.")
                : Result<RuntimeInstallOutcome>.Success(new RuntimeInstallOutcome(installation, package.Name, expected.Value));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result<RuntimeInstallOutcome>.Failure("runtime.install_failed", ex.Message);
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
        }
    }

    /// <summary>
    /// Downloads the package to <paramref name="destination"/>. A package in numbered parts is downloaded part by part
    /// (progress weighted by size) and joined in order; the joined file is what the SHA-256 is checked against.
    /// </summary>
    private async Task<Result> DownloadPackageAsync(
        RuntimeAssetSelection selection,
        string destination,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        if (!selection.IsSplit)
        {
            return await _releaseClient.DownloadFileAsync(selection.Package.DownloadUrl, destination, progress, cancellationToken).ConfigureAwait(false);
        }

        long total = Math.Max(1, selection.Parts.Sum(static p => Math.Max(0, p.SizeBytes)));
        long done = 0;
        string partPath = destination + ".part";
        await using FileStream joined = new(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
        foreach (ReleaseAssetInfo part in selection.Parts)
        {
            long before = done;
            long size = Math.Max(0, part.SizeBytes);
            IProgress<double>? partProgress = progress is null
                ? null
                : new PartProgress(progress, before, size, total);

            Result downloaded = await _releaseClient.DownloadFileAsync(part.DownloadUrl, partPath, partProgress, cancellationToken).ConfigureAwait(false);
            if (downloaded.IsFailure)
            {
                return downloaded;
            }

            await using (FileStream input = new(partPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true))
            {
                await input.CopyToAsync(joined, cancellationToken).ConfigureAwait(false);
            }

            File.Delete(partPath);
            done += size;
        }

        progress?.Report(1.0);
        return Result.Success();
    }

    /// <summary>An UPDATE goes on an installation of the same runtime and channel; a local folder only with explicit consent.</summary>
    private async Task<Result<LocalLarpInstallation>> ResolveUpdateBaseAsync(RuntimeInstallRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.BaseInstallationId))
        {
            return Result<LocalLarpInstallation>.Failure(
                "runtime.update_base_required",
                "An UPDATE package needs an existing installation to update.");
        }

        Result<IReadOnlyList<LocalLarpInstallation>> all = await _runtimeManager.GetInstallationsAsync(cancellationToken).ConfigureAwait(false);
        LocalLarpInstallation? found = all.IsSuccess
            ? all.Value.FirstOrDefault(i => string.Equals(i.Id, request.BaseInstallationId, StringComparison.OrdinalIgnoreCase))
            : null;

        if (found is null)
        {
            return Result<LocalLarpInstallation>.Failure(
                "runtime.update_base_not_found",
                $"Installation '{request.BaseInstallationId}' was not found.");
        }

        bool sameRuntime = string.Equals(found.RuntimeId, request.Runtime.Id, StringComparison.OrdinalIgnoreCase);
        bool sameChannel = found.ChannelId is null || string.Equals(found.ChannelId, request.Channel.Id, StringComparison.OrdinalIgnoreCase);
        if (!sameRuntime || !sameChannel)
        {
            return Result<LocalLarpInstallation>.Failure(
                "runtime.update_base_mismatch",
                $"'{found.DisplayName}' is {found.RuntimeId}/{found.ChannelId ?? "?"}; this update is for {request.Runtime.Id}/{request.Channel.Id}.");
        }

        if (!found.IsManaged && !request.AllowInPlaceUpdate)
        {
            return Result<LocalLarpInstallation>.Failure(
                "runtime.update_in_place_not_confirmed",
                $"Updating the local folder '{found.RootPath}' changes it in place and needs your confirmation.");
        }

        return Result<LocalLarpInstallation>.Success(found);
    }

    /// <summary>
    /// Builds the new managed folder in staging (a FULL payload as is, or a copy of the base with the UPDATE laid over
    /// it), then swaps it into <c>runtimes/</c>. Reinstalling an existing id keeps that folder's user files.
    /// </summary>
    private async Task<Result<string>> InstallManagedAsync(
        string payloadRoot,
        RuntimeManifest runtime,
        RuntimeChannelSpec channel,
        LocalLarpInstallation? baseInstallation,
        RuntimeInstallMarker marker,
        string stagingDir,
        bool replaceBase,
        CancellationToken cancellationToken)
    {
        string id = ManagedInstallationIds.Create(runtime, channel, marker.Tag);
        string target = _paths.GetManagedInstallationDirectory(id)
            ?? throw new InvalidOperationException($"Installation id '{id}' does not map to a folder.");

        // Incremental UPDATE + overwrite: apply only new/changed files onto the existing managed base and rename it to the new tag.
        if (baseInstallation is not null && replaceBase)
        {
            Result<string> inPlace = ApplyInPlace(payloadRoot, baseInstallation, runtime.PackageLayout, stagingDir);
            if (inPlace.IsFailure)
            {
                return inPlace;
            }

            if (ResolvePackageRoot(baseInstallation.RootPath, runtime.PackageLayout.ExecutableRelativePaths) != baseInstallation.RootPath)
            {
                return Result<string>.Failure("runtime.package_invalid", "The updated installation has no larp executable.");
            }

            await RuntimeInstallMarkerFile.WriteAsync(baseInstallation.RootPath, marker, cancellationToken).ConfigureAwait(false);

            if (!string.Equals(baseInstallation.Id, id, StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (Directory.Exists(target))
                {
                    string previous = Path.Combine(stagingDir, "previous");
                    Directory.Move(target, previous);
                    Directory.Move(baseInstallation.RootPath, target);
                    CarryOverUserFiles(previous, target, runtime.PackageLayout.UserOverrideFile);
                }
                else
                {
                    Directory.Move(baseInstallation.RootPath, target);
                }
            }

            return Result<string>.Success(id);
        }

        string newRoot = payloadRoot;
        if (baseInstallation is not null)
        {
            newRoot = Path.Combine(stagingDir, "updated");
            CopyDirectory(baseInstallation.RootPath, newRoot);
            OverlayDirectory(payloadRoot, newRoot, runtime.PackageLayout.UserOverrideFile, backupRoot: null, createdFiles: null);
            if (ResolvePackageRoot(newRoot, runtime.PackageLayout.ExecutableRelativePaths) != newRoot)
            {
                return Result<string>.Failure("runtime.package_invalid", "The updated installation has no larp executable.");
            }
        }

        await RuntimeInstallMarkerFile.WriteAsync(newRoot, marker, cancellationToken).ConfigureAwait(false);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        if (Directory.Exists(target))
        {
            string previous = Path.Combine(stagingDir, "previous");
            Directory.Move(target, previous);
            Directory.Move(newRoot, target);
            CarryOverUserFiles(previous, target, runtime.PackageLayout.UserOverrideFile);
        }
        else
        {
            Directory.Move(newRoot, target);
        }

        return Result<string>.Success(id);
    }

    /// <summary>
    /// Lays an UPDATE over a local folder the user confirmed. Every file it replaces is backed up first and put back
    /// (and every file it added removed) if anything fails, so the folder is either updated or left as it was.
    /// </summary>
    private static Result<string> ApplyInPlace(string payloadRoot, LocalLarpInstallation target, RuntimePackageLayout layout, string stagingDir)
    {
        string backupRoot = Path.Combine(stagingDir, "rollback");
        List<string> created = [];
        try
        {
            OverlayDirectory(payloadRoot, target.RootPath, layout.UserOverrideFile, backupRoot, created);
            return Result<string>.Success(target.Id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            foreach (string file in created)
            {
                TryDeleteFile(file);
            }

            if (Directory.Exists(backupRoot))
            {
                CopyDirectory(backupRoot, target.RootPath);
            }

            return Result<string>.Failure("runtime.update_in_place_failed", $"The update was rolled back: {ex.Message}");
        }
    }

    /// <summary>
    /// Copies every payload file into <paramref name="targetRoot"/>, except user state that already exists there
    /// (<see cref="RuntimeUpdatePolicy"/>). With <paramref name="backupRoot"/>, replaced files are copied there first.
    /// </summary>
    private static void OverlayDirectory(
        string payloadRoot,
        string targetRoot,
        string? userOverrideFile,
        string? backupRoot,
        List<string>? createdFiles)
    {
        foreach (string source in Directory.EnumerateFiles(payloadRoot, "*", FileTreeEnumeration))
        {
            string relative = Path.GetRelativePath(payloadRoot, source);
            string destination = Path.Combine(targetRoot, relative);
            bool exists = File.Exists(destination);

            if (exists && RuntimeUpdatePolicy.IsPreserved(relative, userOverrideFile))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (exists && backupRoot is not null)
            {
                string backup = Path.Combine(backupRoot, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                File.Copy(destination, backup, overwrite: true);
            }
            else if (!exists)
            {
                createdFiles?.Add(destination);
            }

            File.Copy(source, destination, overwrite: true);
        }
    }

    /// <summary>Moves user state (saves, caches, own settings, BYOF files) from a replaced folder into its successor.</summary>
    private static void CarryOverUserFiles(string previousRoot, string newRoot, string? userOverrideFile)
    {
        IEnumerable<string> entries = RuntimeUpdatePolicy.PreservedEntries
            .Concat(userOverrideFile is null ? [] : [userOverrideFile])
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (string entry in entries)
        {
            string relative = entry.Replace('\\', '/').TrimEnd('/').Replace('/', Path.DirectorySeparatorChar);
            string from = Path.Combine(previousRoot, relative);
            string to = Path.Combine(newRoot, relative);

            if (Directory.Exists(from) && !Directory.Exists(to))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                Directory.Move(from, to);
            }
            else if (File.Exists(from) && !File.Exists(to))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Move(from, to);
            }
        }
    }

    /// <summary>
    /// The SHA-256 the package must have. Every source that names one (GitHub's asset digest, the channel's checksum
    /// file, the release notes' table) must agree; with no source the install is refused.
    /// </summary>
    private async Task<Result<string>> ResolveVerifiedDigestAsync(
        LarpReleaseInfo release,
        ReleaseAssetInfo package,
        ReleaseAssetInfo? checksumAsset,
        CancellationToken cancellationToken)
    {
        List<(string Source, string Digest)> digests = [];

        if (ReleaseChecksums.Normalize(package.Sha256Digest) is { } assetDigest)
        {
            digests.Add(("GitHub", assetDigest));
        }

        if (ReleaseChecksums.Parse(release.BodyMarkdown).TryGetValue(package.Name, out string? notesDigest))
        {
            digests.Add(("release notes", notesDigest));
        }

        if (checksumAsset is not null)
        {
            Result<string> text = await _releaseClient.DownloadTextAsync(checksumAsset.DownloadUrl, cancellationToken).ConfigureAwait(false);
            if (text.IsFailure)
            {
                return Result<string>.Failure(
                    "runtime.checksum_unavailable",
                    $"Could not read {checksumAsset.Name}: {text.Error!.Message}");
            }

            if (DigestFromChecksumFile(text.Value, checksumAsset.Name, package.Name) is { } fileDigest)
            {
                digests.Add((checksumAsset.Name, fileDigest));
            }
        }

        if (digests.Count == 0)
        {
            return Result<string>.Failure(
                "runtime.checksum_missing",
                $"No SHA-256 is published for '{package.Name}', so it cannot be verified.");
        }

        string[] distinct = [.. digests.Select(static d => d.Digest).Distinct(StringComparer.Ordinal)];
        if (distinct.Length > 1)
        {
            return Result<string>.Failure(
                "runtime.checksum_conflict",
                $"Published SHA-256 values for '{package.Name}' disagree: {string.Join("; ", digests.Select(static d => $"{d.Source} {d.Digest}"))}.");
        }

        return Result<string>.Success(distinct[0]);
    }

    private async Task<string?> ResolveExpectedSha256Async(
        LarpReleaseInfo release,
        ReleaseAssetInfo archiveAsset,
        CancellationToken cancellationToken)
    {
        if (ReleaseChecksums.Normalize(archiveAsset.Sha256Digest) is { } digest)
        {
            return digest;
        }

        ReleaseAssetInfo? shaAsset = release.Assets.FirstOrDefault(a =>
            a.Name.Equals($"{archiveAsset.Name}.sha256", StringComparison.OrdinalIgnoreCase) ||
            a.Name.Equals("SHA256SUMS", StringComparison.OrdinalIgnoreCase) ||
            a.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));

        if (shaAsset is null)
        {
            return null;
        }

        Result<string> shaText = await _releaseClient.DownloadTextAsync(shaAsset.DownloadUrl, cancellationToken).ConfigureAwait(false);
        return shaText.IsFailure ? null : DigestFromChecksumFile(shaText.Value, shaAsset.Name, archiveAsset.Name);
    }

    /// <summary>The digest a checksum file gives for <paramref name="packageName"/>; a bare <c>&lt;package&gt;.sha256</c> may hold only the hash.</summary>
    private static string? DigestFromChecksumFile(string text, string checksumFileName, string packageName)
    {
        if (ReleaseChecksums.Parse(text).TryGetValue(packageName, out string? listed))
        {
            return listed;
        }

        if (!checksumFileName.Equals($"{packageName}.sha256", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string firstToken = text.Trim().Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        return ReleaseChecksums.Normalize(firstToken);
    }

    /// <summary>
    /// Lays a verified package out in <paramref name="destinationDirectory"/>: a <c>.zip</c> is extracted, and a bare
    /// <c>.exe</c> (MiniXS publishes only <c>MiniXS.exe</c>) becomes the folder's one file, under its release name.
    /// </summary>
    public static Result UnpackPackage(string downloadedFile, string packageName, string destinationDirectory)
    {
        if (packageName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            ExtractZipSafely(downloadedFile, destinationDirectory);
            return Result.Success();
        }

        // The asset name becomes a file name: nothing that could leave the folder or is not a plain name.
        if (!packageName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            || packageName.StartsWith('.')
            || packageName.IndexOfAny(['/', '\\', ':']) >= 0
            || packageName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return Result.Failure(
                "runtime.package_invalid",
                $"'{packageName}' is neither a .zip archive nor a program LL can install.");
        }

        Directory.CreateDirectory(destinationDirectory);
        File.Move(downloadedFile, Path.Combine(destinationDirectory, packageName));
        return Result.Success();
    }

    internal static void ExtractZipSafely(string zipFilePath, string destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);
        string fullDestRoot = Path.GetFullPath(destinationDirectory);
        if (!fullDestRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            fullDestRoot += Path.DirectorySeparatorChar;
        }

        using ZipArchive archive = ZipFile.OpenRead(zipFilePath);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            string targetPath = Path.GetFullPath(Path.Combine(fullDestRoot, entry.FullName));
            if (!targetPath.StartsWith(fullDestRoot, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Blocked unsafe Zip-Slip entry: '{entry.FullName}'.");
            }

            string? parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            entry.ExtractToFile(targetPath, overwrite: true);
        }
    }

    /// <summary>
    /// The package root inside an extracted zip: the first level (the zip itself or up to two wrapping folders, such as
    /// LarpCity's <c>Larp/</c>) that holds one of the layout's executables. <see langword="null"/> when none does.
    /// A wrapping level may have loose files beside its single folder (LarpCity Neo ships <c>README-NEO.txt</c> next to
    /// <c>LarpNeo/</c>); they are left out of the installation.
    /// </summary>
    internal static string? ResolvePackageRoot(string extractDir, IReadOnlyList<string> executableRelativePaths)
    {
        string current = extractDir;
        for (int depth = 0; depth < 3; depth++)
        {
            if (executableRelativePaths.Any(p => File.Exists(Path.Combine(current, p.Replace('/', Path.DirectorySeparatorChar)))))
            {
                return current;
            }

            string[] subDirs = Directory.GetDirectories(current);
            if (subDirs.Length != 1)
            {
                return null;
            }

            current = subDirs[0];
        }

        return null;
    }

    private static readonly EnumerationOptions FileTreeEnumeration = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false
    };

    private static void CopyDirectory(string sourceRoot, string targetRoot)
    {
        Directory.CreateDirectory(targetRoot);
        foreach (string directory in Directory.EnumerateDirectories(sourceRoot, "*", FileTreeEnumeration))
        {
            Directory.CreateDirectory(Path.Combine(targetRoot, Path.GetRelativePath(sourceRoot, directory)));
        }

        foreach (string file in Directory.EnumerateFiles(sourceRoot, "*", FileTreeEnumeration))
        {
            File.Copy(file, Path.Combine(targetRoot, Path.GetRelativePath(sourceRoot, file)), overwrite: true);
        }
    }

    private static string ResolveExtractedContentRoot(string extractDir)
    {
        string[] subDirs = Directory.GetDirectories(extractDir);
        string[] files = Directory.GetFiles(extractDir);
        return subDirs.Length == 1 && files.Length == 0 ? subDirs[0] : extractDir;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort while rolling back.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of staging directory.
        }
    }

    /// <summary>One part's 0..1 progress as the whole package's, reported on the caller's thread.</summary>
    private sealed class PartProgress(IProgress<double> whole, long before, long size, long total) : IProgress<double>
    {
        public void Report(double value) => whole.Report(Math.Clamp((before + (value * size)) / total, 0.0, 1.0));
    }
}
