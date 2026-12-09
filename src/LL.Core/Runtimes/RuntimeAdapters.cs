using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Diagnostics;
using LL.Core.Hardware;
using LL.Core.Presets;
using LL.Core.Updates;

namespace LL.Core.Runtimes;

/// <summary>
/// Behaviour that differs between runtime families (ADR-007, level 2): asset selection, changelog reading,
/// the <c>larp.exe</c> invocation, hardware presets and crash advice. Manifest data covers everything else.
/// </summary>
public interface IRuntimeAdapter
{
    public RuntimeAdapterFamily Family { get; }

    public Result<RuntimeAssetSelection> SelectAssets(
        RuntimeManifest manifest,
        RuntimeChannelSpec channel,
        LarpReleaseInfo release,
        RuntimeInstallMode mode);

    public ChangelogAnalysis AnalyzeChangelog(RuntimeManifest manifest, string? markdown);

    /// <summary>CLI arguments, <c>LARP_*</c> variables and <c>options.ini</c> values for one launch.</summary>
    public Result<LarpInvocationPlan> BuildInvocationPlan(
        RuntimeManifest manifest,
        LaunchProfile profile,
        string gameExecutablePath,
        RuntimeLaunchContext context);

    /// <summary>Hardware-aware defaults for this runtime, keeping the baseline's personal choices (input, display).</summary>
    public LaunchProfile RecommendProfile(RuntimeManifest manifest, HardwareProfile hardware, LaunchProfile? baseline = null);

    /// <summary>Advice for a failed run, grounded in the runtime's own troubleshooting guide.</summary>
    public CrashAdvice AnalyzeCrash(RuntimeManifest manifest, int exitCode, string? logExcerpt = null);
}

/// <summary>
/// <c>iceboerg00/larp-amd</c>: one zip per release. Older releases named the zip differently
/// (<c>larp-amd-fix-*.zip</c>), so a <c>FULL</c> request falls back to the release's only zip.
/// </summary>
public sealed class LarpAmdRuntimeAdapter : IRuntimeAdapter
{
    public RuntimeAdapterFamily Family => RuntimeAdapterFamily.LarpAmd;

    public Result<RuntimeAssetSelection> SelectAssets(
        RuntimeManifest manifest,
        RuntimeChannelSpec channel,
        LarpReleaseInfo release,
        RuntimeInstallMode mode)
    {
        Result<RuntimeAssetSelection> selected = RuntimeReleaseMatcher.SelectAssets(channel, release, mode);
        if (selected.IsSuccess || mode != RuntimeInstallMode.Full || selected.Error?.Code != "runtime.asset_not_found")
        {
            return selected;
        }

        ReleaseAssetInfo[] zips = [.. release.Assets.Where(static a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))];
        return zips.Length == 1
            ? Result<RuntimeAssetSelection>.Success(new RuntimeAssetSelection(
                zips[0],
                RuntimeInstallMode.Full,
                RuntimeReleaseMatcher.FindChecksumAsset(channel, release, zips[0])))
            : selected;
    }

    public ChangelogAnalysis AnalyzeChangelog(RuntimeManifest manifest, string? markdown) =>
        RuntimeChangelogAnalyzer.Analyze(manifest.ChangelogRules, markdown);

    public Result<LarpInvocationPlan> BuildInvocationPlan(
        RuntimeManifest manifest,
        LaunchProfile profile,
        string gameExecutablePath,
        RuntimeLaunchContext context) =>
        RuntimeLaunchPlanner.BuildLarpAmdLineage(manifest, profile, gameExecutablePath, context);

    public LaunchProfile RecommendProfile(RuntimeManifest manifest, HardwareProfile hardware, LaunchProfile? baseline = null) =>
        new SmartPresetEngine().RecommendProfile(hardware, baseline);

    public CrashAdvice AnalyzeCrash(RuntimeManifest manifest, int exitCode, string? logExcerpt = null) =>
        new CrashAdvisor().Analyze(exitCode, logExcerpt);
}

/// <summary><c>larpcity/larp</c>: several channels per release, strict <c>FULL</c>/<c>UPDATE</c> asset names.</summary>
public sealed class LarpCityRuntimeAdapter : IRuntimeAdapter
{
    public RuntimeAdapterFamily Family => RuntimeAdapterFamily.LarpCity;

    public Result<RuntimeAssetSelection> SelectAssets(
        RuntimeManifest manifest,
        RuntimeChannelSpec channel,
        LarpReleaseInfo release,
        RuntimeInstallMode mode) =>
        mode == RuntimeInstallMode.IncrementalUpdate && !manifest.Capabilities.SupportsIncrementalUpdate
            ? Result<RuntimeAssetSelection>.Failure("runtime.update_not_offered", $"'{manifest.DisplayName}' does not support incremental updates.")
            : RuntimeReleaseMatcher.SelectAssets(channel, release, mode);

    public ChangelogAnalysis AnalyzeChangelog(RuntimeManifest manifest, string? markdown) =>
        RuntimeChangelogAnalyzer.Analyze(manifest.ChangelogRules, markdown);

    public Result<LarpInvocationPlan> BuildInvocationPlan(
        RuntimeManifest manifest,
        LaunchProfile profile,
        string gameExecutablePath,
        RuntimeLaunchContext context) =>
        RuntimeLaunchPlanner.BuildLarpCity(manifest, profile, gameExecutablePath, context);

    public LaunchProfile RecommendProfile(RuntimeManifest manifest, HardwareProfile hardware, LaunchProfile? baseline = null) =>
        LarpCityGuidance.RecommendProfile(hardware, baseline);

    public CrashAdvice AnalyzeCrash(RuntimeManifest manifest, int exitCode, string? logExcerpt = null) =>
        LarpCityGuidance.AnalyzeCrash(exitCode, logExcerpt);
}

/// <summary>Community forks described only by a catalog file: everything comes from the manifest.</summary>
public sealed class GenericLarpRuntimeAdapter : IRuntimeAdapter
{
    public RuntimeAdapterFamily Family => RuntimeAdapterFamily.GenericLarp;

    public Result<RuntimeAssetSelection> SelectAssets(
        RuntimeManifest manifest,
        RuntimeChannelSpec channel,
        LarpReleaseInfo release,
        RuntimeInstallMode mode) =>
        mode == RuntimeInstallMode.IncrementalUpdate && !manifest.Capabilities.SupportsIncrementalUpdate
            ? Result<RuntimeAssetSelection>.Failure("runtime.update_not_offered", $"'{manifest.DisplayName}' does not support incremental updates.")
            : RuntimeReleaseMatcher.SelectAssets(channel, release, mode);

    public ChangelogAnalysis AnalyzeChangelog(RuntimeManifest manifest, string? markdown) =>
        RuntimeChangelogAnalyzer.Analyze(manifest.ChangelogRules, markdown);

    public Result<LarpInvocationPlan> BuildInvocationPlan(
        RuntimeManifest manifest,
        LaunchProfile profile,
        string gameExecutablePath,
        RuntimeLaunchContext context) =>
        RuntimeLaunchPlanner.BuildLarpAmdLineage(manifest, profile, gameExecutablePath, context);

    public LaunchProfile RecommendProfile(RuntimeManifest manifest, HardwareProfile hardware, LaunchProfile? baseline = null) =>
        new SmartPresetEngine().RecommendProfile(hardware, baseline);

    public CrashAdvice AnalyzeCrash(RuntimeManifest manifest, int exitCode, string? logExcerpt = null) =>
        new CrashAdvisor().Analyze(exitCode, logExcerpt);
}

/// <summary>Explicit family → adapter map (no reflection); unknown families use the generic adapter.</summary>
public sealed class RuntimeAdapterRegistry
{
    private readonly IReadOnlyDictionary<RuntimeAdapterFamily, IRuntimeAdapter> _adapters;
    private readonly IRuntimeAdapter _fallback;

    public RuntimeAdapterRegistry(IEnumerable<IRuntimeAdapter> adapters)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        Dictionary<RuntimeAdapterFamily, IRuntimeAdapter> map = [];
        foreach (IRuntimeAdapter adapter in adapters)
        {
            map[adapter.Family] = adapter;
        }

        _adapters = map;
        _fallback = map.TryGetValue(RuntimeAdapterFamily.GenericLarp, out IRuntimeAdapter? generic) ? generic : new GenericLarpRuntimeAdapter();
    }

    public static RuntimeAdapterRegistry CreateDefault() =>
        new([new LarpAmdRuntimeAdapter(), new LarpCityRuntimeAdapter(), new GenericLarpRuntimeAdapter()]);

    public IRuntimeAdapter Resolve(RuntimeManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return _adapters.TryGetValue(manifest.AdapterFamily, out IRuntimeAdapter? adapter) ? adapter : _fallback;
    }
}
