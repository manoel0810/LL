using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Infrastructure.System;

namespace LL.Infrastructure.Execution;

public sealed record LarpRunnerOptions(string? CompatibilityWrapperPath = null);

/// <summary>
/// Launches <c>larp.exe</c> natively on Windows or via a configured compatibility wrapper (Wine/Proton/CrossOver) on macOS/Linux,
/// injecting isolated <c>LARP_DATA_DIR</c> and all <c>LARP_*</c> variables.
/// </summary>
public sealed class LarpProcessRunner : ILarpProcessRunner
{
    private readonly IProcessExecutor _processExecutor;
    private readonly WorkspacePaths _paths;
    private readonly LarpRunnerOptions _options;

    public LarpProcessRunner(
        IProcessExecutor processExecutor,
        WorkspacePaths paths,
        LarpRunnerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(processExecutor);
        ArgumentNullException.ThrowIfNull(paths);

        _processExecutor = processExecutor;
        _paths = paths;
        _options = options ?? new LarpRunnerOptions();
    }

    public async Task<Result<int>> RunAsync(
        string runtimeTag,
        LarpInvocationPlan invocationPlan,
        IProgress<string>? outputLog = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invocationPlan);

        if (string.IsNullOrWhiteSpace(runtimeTag))
        {
            return Result<int>.Failure("runner.invalid_tag", "Runtime tag cannot be empty.");
        }

        string runtimeDir = _paths.GetRuntimeDirectory(runtimeTag);
        string? larpExe = ResolveLarpExecutable(runtimeDir);
        if (larpExe is null)
        {
            return Result<int>.Failure(
                "runner.executable_not_found",
                $"Could not locate larp.exe inside runtime '{runtimeTag}'.");
        }

        Directory.CreateDirectory(_paths.DataDirectory);

        Dictionary<string, string> env = new(invocationPlan.EnvironmentVariables, StringComparer.Ordinal)
        {
            ["LARP_DATA_DIR"] = _paths.DataDirectory,
            ["LARP_CACHE_DIR"] = Path.Combine(_paths.DataDirectory, "cache")
        };

        string targetExecutable;
        List<string> finalArgs;

        if (OperatingSystem.IsWindows())
        {
            targetExecutable = larpExe;
            finalArgs = [.. invocationPlan.Arguments];
        }
        else
        {
            if (string.IsNullOrWhiteSpace(_options.CompatibilityWrapperPath))
            {
                return Result<int>.Failure(
                    "runner.wrapper_required",
                    "Running larp.exe on macOS/Linux requires a configured Wine/Proton/CrossOver compatibility wrapper path.");
            }

            targetExecutable = _options.CompatibilityWrapperPath.Trim();
            finalArgs = [larpExe, .. invocationPlan.Arguments];
        }

        ProcessStartSpec spec = new(
            targetExecutable,
            finalArgs,
            Path.GetDirectoryName(larpExe),
            env);

        Result<ProcessExecutionResult> execResult = await _processExecutor
            .RunAsync(spec, outputLog, cancellationToken)
            .ConfigureAwait(false);

        return execResult.IsSuccess
            ? Result<int>.Success(execResult.Value.ExitCode)
            : Result<int>.Failure(execResult.Error!);
    }

    internal static string? ResolveLarpExecutable(string runtimeDir)
    {
        if (!Directory.Exists(runtimeDir))
        {
            return null;
        }

        string binCandidate = Path.Combine(runtimeDir, "bin", "larp.exe");
        if (File.Exists(binCandidate))
        {
            return binCandidate;
        }

        string rootCandidate = Path.Combine(runtimeDir, "larp.exe");
        if (File.Exists(rootCandidate))
        {
            return rootCandidate;
        }

        return Directory.EnumerateFiles(runtimeDir, "larp.exe", SearchOption.AllDirectories).FirstOrDefault();
    }
}
