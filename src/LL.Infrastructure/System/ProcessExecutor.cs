using System.Diagnostics;
using System.Text;
using LL.Core.Common;

namespace LL.Infrastructure.System;

public sealed record ProcessStartSpec(
    string FileName,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory = null,
    IReadOnlyDictionary<string, string>? EnvironmentVariables = null,
    TimeSpan? Timeout = null);

public sealed record ProcessExecutionResult(int ExitCode, string StandardOutput, string StandardError);

public interface IProcessExecutor
{
    public Task<Result<ProcessExecutionResult>> RunAsync(
        ProcessStartSpec spec,
        IProgress<string>? outputLine = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Cross-platform <see cref="Process"/> adapter supporting streaming output, timeouts, and cancellation.
/// </summary>
public sealed class SystemProcessExecutor : IProcessExecutor
{
    public async Task<Result<ProcessExecutionResult>> RunAsync(
        ProcessStartSpec spec,
        IProgress<string>? outputLine = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(spec);

        if (string.IsNullOrWhiteSpace(spec.FileName))
        {
            return Result<ProcessExecutionResult>.Failure("process.missing_executable", "Executable path cannot be empty.");
        }

        ProcessStartInfo startInfo = new()
        {
            FileName = spec.FileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        if (!string.IsNullOrWhiteSpace(spec.WorkingDirectory))
        {
            startInfo.WorkingDirectory = spec.WorkingDirectory;
        }

        foreach (string arg in spec.Arguments)
        {
            startInfo.ArgumentList.Add(arg);
        }

        if (spec.EnvironmentVariables is not null)
        {
            foreach (KeyValuePair<string, string> kvp in spec.EnvironmentVariables)
            {
                startInfo.Environment[kvp.Key] = kvp.Value;
            }
        }

        try
        {
            using Process process = new() { StartInfo = startInfo };
            StringBuilder stdout = new();
            StringBuilder stderr = new();

            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is not null)
                {
                    stdout.AppendLine(e.Data);
                    outputLine?.Report(e.Data);
                }
            };

            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not null)
                {
                    stderr.AppendLine(e.Data);
                    outputLine?.Report(e.Data);
                }
            };

            if (!process.Start())
            {
                return Result<ProcessExecutionResult>.Failure("process.start_failed", $"Failed to start '{spec.FileName}'.");
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using CancellationTokenSource? timeoutCts = spec.Timeout is { } timeout
                ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
                : null;
            if (timeoutCts is not null && spec.Timeout is { } duration)
            {
                timeoutCts.CancelAfter(duration);
            }

            CancellationToken effectiveToken = timeoutCts?.Token ?? cancellationToken;
            try
            {
                await process.WaitForExitAsync(effectiveToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                TryKill(process);
                return Result<ProcessExecutionResult>.Failure("process.timeout", $"Process '{spec.FileName}' timed out.");
            }
            catch (OperationCanceledException)
            {
                TryKill(process);
                throw;
            }

            return Result<ProcessExecutionResult>.Success(
                new ProcessExecutionResult(process.ExitCode, stdout.ToString(), stderr.ToString()));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result<ProcessExecutionResult>.Failure("process.execution_error", ex.Message);
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Ignore race if process exited concurrently.
        }
    }
}
