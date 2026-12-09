using LL.Core.Hardware;

namespace LL.Core.Runtimes;

/// <summary>How a local folder's runtime was identified, strongest first.</summary>
public enum RuntimeDetectionConfidence
{
    /// <summary>Declared by an <c>ll-runtime.json</c> that LL wrote when it installed the folder.</summary>
    Declared = 0,

    /// <summary>A runtime's <c>buildTextRegex</c> matched the folder's <c>BUILD.txt</c>.</summary>
    BuildText = 1,

    /// <summary>One of a runtime's marker files or folders exists.</summary>
    MarkerFiles = 2,

    /// <summary>Nothing matched; the default runtime (<c>larp-amd</c>) is assumed and the user may correct it.</summary>
    Fallback = 3
}

/// <summary>
/// What LL saw in a local <c>larp</c> folder, gathered by the infrastructure layer so detection stays pure.
/// <paramref name="RelativePaths"/> lists files and folders relative to the package root (any separator).
/// </summary>
public sealed record LocalPackageSnapshot(
    string FolderName,
    IReadOnlyCollection<string> RelativePaths,
    string? BuildText = null,
    string? DeclaredRuntimeId = null,
    string? DeclaredChannelId = null);

/// <summary>The runtime (and, when it can tell, channel and tag) a local folder belongs to.</summary>
public sealed record RuntimeDetection(
    RuntimeManifest Runtime,
    string? ChannelId,
    string? Tag,
    RuntimeDetectionConfidence Confidence);

/// <summary>
/// The merged runtime catalog: bundled manifests, replaced or extended by the user's
/// <c>&lt;Workspace&gt;/runtimes-catalog/*.json</c> (same id wins), like <c>locales/</c>.
/// Answers channel and detection questions without any I/O.
/// </summary>
public sealed class RuntimeCatalog
{
    private RuntimeCatalog(IReadOnlyList<RuntimeManifest> runtimes) => Runtimes = runtimes;

    /// <summary>Bundled runtimes first in their given order, then user-only runtimes by display name.</summary>
    public IReadOnlyList<RuntimeManifest> Runtimes { get; }

    /// <summary><c>larp-amd</c> when present (the runtime of pre-catalog installs), otherwise the first runtime.</summary>
    public RuntimeManifest? DefaultRuntime => Find(RuntimeIds.LarpAmd) ?? Runtimes.FirstOrDefault();

    public static RuntimeCatalog Create(IEnumerable<RuntimeManifest> bundled, IEnumerable<RuntimeManifest>? userManifests = null)
    {
        ArgumentNullException.ThrowIfNull(bundled);

        List<RuntimeManifest> merged = [];
        foreach (RuntimeManifest manifest in bundled)
        {
            int existing = merged.FindIndex(m => SameId(m.Id, manifest.Id));
            if (existing >= 0)
            {
                merged[existing] = manifest with { IsBuiltIn = true };
            }
            else
            {
                merged.Add(manifest with { IsBuiltIn = true });
            }
        }

        List<RuntimeManifest> userOnly = [];
        foreach (RuntimeManifest manifest in userManifests ?? [])
        {
            RuntimeManifest user = manifest with { IsBuiltIn = false };
            int bundledIndex = merged.FindIndex(m => SameId(m.Id, user.Id));
            if (bundledIndex >= 0)
            {
                merged[bundledIndex] = user;
                continue;
            }

            int userIndex = userOnly.FindIndex(m => SameId(m.Id, user.Id));
            if (userIndex >= 0)
            {
                userOnly[userIndex] = user;
            }
            else
            {
                userOnly.Add(user);
            }
        }

        merged.AddRange(userOnly.OrderBy(static m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase));
        return new RuntimeCatalog(merged);
    }

    public RuntimeManifest? Find(string? runtimeId) =>
        string.IsNullOrWhiteSpace(runtimeId) ? null : Runtimes.FirstOrDefault(m => SameId(m.Id, runtimeId));

    /// <summary>
    /// Channels whose OS and GPU vendor lists accept the hardware. Unknown OS/vendor (or no hardware) accepts
    /// every channel, since nothing rules it out.
    /// </summary>
    public static IReadOnlyList<RuntimeChannelSpec> CompatibleChannels(RuntimeManifest runtime, HardwareProfile? hardware)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        return [.. runtime.Channels.Where(c => IsCompatible(c, hardware))];
    }

    /// <summary>
    /// The most specific compatible channel: one made for the user's GPU vendor beats one for every vendor
    /// (e.g. LarpCity <c>windows-amd</c> over a generic build), ties keep the manifest's order. With no known GPU
    /// vendor there is nothing to be specific about, so the manifest's first compatible channel wins.
    /// </summary>
    public static RuntimeChannelSpec? RecommendChannel(RuntimeManifest runtime, HardwareProfile? hardware)
    {
        IReadOnlyList<RuntimeChannelSpec> compatible = CompatibleChannels(runtime, hardware);
        if (hardware is null || hardware.GpuVendor == GpuVendor.Unknown)
        {
            return compatible.FirstOrDefault();
        }

        return compatible
            .Select(static (channel, index) => (channel, index))
            .OrderBy(static x => x.channel.GpuVendors.Count)
            .ThenBy(static x => x.index)
            .Select(static x => x.channel)
            .FirstOrDefault();
    }

    public static bool IsCompatible(RuntimeChannelSpec channel, HardwareProfile? hardware)
    {
        ArgumentNullException.ThrowIfNull(channel);
        if (hardware is null)
        {
            return true;
        }

        bool osOk = hardware.Os == HostOs.Unknown || channel.OperatingSystems.Contains(hardware.Os);
        bool gpuOk = hardware.GpuVendor == GpuVendor.Unknown || channel.GpuVendors.Contains(hardware.GpuVendor);
        return osOk && gpuOk;
    }

    /// <summary>
    /// Identifies which runtime a local folder belongs to: its declared <c>ll-runtime.json</c>, then
    /// <c>BUILD.txt</c> patterns, then marker files (higher <c>priority</c> first), then the default runtime.
    /// Returns <see langword="null"/> only for an empty catalog.
    /// </summary>
    public RuntimeDetection? Detect(LocalPackageSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (Find(snapshot.DeclaredRuntimeId) is { } declared)
        {
            string? channel = declared.FindChannel(snapshot.DeclaredChannelId)?.Id ?? InferChannel(declared, snapshot.FolderName);
            return new RuntimeDetection(declared, channel, InferTag(declared, snapshot.FolderName), RuntimeDetectionConfidence.Declared);
        }

        RuntimeManifest[] byPriority = [.. Runtimes
            .Select(static (manifest, index) => (manifest, index))
            .OrderByDescending(static x => x.manifest.DetectionSignatures.Priority)
            .ThenBy(static x => x.index)
            .Select(static x => x.manifest)];

        if (!string.IsNullOrWhiteSpace(snapshot.BuildText)
            && byPriority.FirstOrDefault(m => RuntimePatterns.IsMatch(m.DetectionSignatures.BuildTextRegex, snapshot.BuildText)) is { } byBuild)
        {
            return Detected(byBuild, snapshot, RuntimeDetectionConfidence.BuildText);
        }

        HashSet<string> present = new(snapshot.RelativePaths.Select(NormalizePath), StringComparer.OrdinalIgnoreCase);
        if (byPriority.FirstOrDefault(m => m.DetectionSignatures.MarkerFilesAny.Any(marker => present.Contains(NormalizePath(marker)))) is { } byMarker)
        {
            return Detected(byMarker, snapshot, RuntimeDetectionConfidence.MarkerFiles);
        }

        return DefaultRuntime is { } fallback ? Detected(fallback, snapshot, RuntimeDetectionConfidence.Fallback) : null;
    }

    private static RuntimeDetection Detected(RuntimeManifest runtime, LocalPackageSnapshot snapshot, RuntimeDetectionConfidence confidence) =>
        new(runtime, InferChannel(runtime, snapshot.FolderName), InferTag(runtime, snapshot.FolderName), confidence);

    /// <summary>
    /// A runtime with one channel always uses it; otherwise the folder name (often the zip's name) must match
    /// exactly one channel's asset pattern.
    /// </summary>
    private static string? InferChannel(RuntimeManifest runtime, string folderName)
    {
        if (runtime.Channels.Count == 1)
        {
            return runtime.Channels[0].Id;
        }

        string asZip = folderName + ".zip";
        RuntimeChannelSpec[] matches = [.. runtime.Channels.Where(c =>
            RuntimePatterns.IsMatch(c.FullAssetPattern, asZip) || RuntimePatterns.IsMatch(c.UpdateAssetPattern, asZip))];
        return matches.Length == 1 ? matches[0].Id : null;
    }

    private static string? InferTag(RuntimeManifest runtime, string folderName) =>
        RuntimePatterns.Match(runtime.DetectionSignatures.TagRegexFromFolder, folderName) is { Success: true } match
            ? match.Value
            : null;

    private static string NormalizePath(string path) => path.Replace('\\', '/').Trim('/');

    private static bool SameId(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
