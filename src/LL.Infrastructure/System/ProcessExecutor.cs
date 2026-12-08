using System.Diagnostics;
using System.Text;
using LL.Core.Common;

namespace LL.Infrastructure.System;

/// <param name="OutputLogPath">When set, every stdout/stderr line is appended to this file (created anew) and only a
/// short tail is kept in memory, so long game sessions do not grow the launcher's memory.</param>
/// <param name="ClearInheritedEnvironmentPrefix">Inherited variables starting with this prefix are removed before
/// <paramref name="EnvironmentVariables"/> are applied (upstream launch.ps1 clears every inherited <c>LARP_*</c>).</param>
public sealed record ProcessStartSpec(
    string FileName,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory = null,
    IReadOnlyDictionary<string, string>? EnvironmentVariables = null,
    TimeSpan? Timeout = null,
    string? OutputLogPath = null,
    string? ClearInheritedEnvironmentPrefix = null,
    IProgress<int>? ProcessStarted = null);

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

        if (!string.IsNullOrEmpty(spec.ClearInheritedEnvironmentPrefix))
        {
            foreach (string key in startInfo.Environment.Keys
                .Where(k => k.StartsWith(spec.ClearInheritedEnvironmentPrefix, StringComparison.OrdinalIgnoreCase))
                .ToArray())
            {
                startInfo.Environment.Remove(key);
            }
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
            using OutputSink stdout = new(spec.OutputLogPath);
            OutputSink stderr = stdout.LogsToFile ? stdout : new OutputSink(null);

            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is not null)
                {
                    stdout.Append(e.Data);
                    outputLine?.Report(e.Data);
                }
            };

            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not null)
                {
                    stderr.Append(e.Data);
                    outputLine?.Report(e.Data);
                }
            };

            if (!process.Start())
            {
                return Result<ProcessExecutionResult>.Failure("process.start_failed", $"Failed to start '{spec.FileName}'.");
            }

            spec.ProcessStarted?.Report(process.Id);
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

            string standardOutput = stdout.ToString();
            string standardError = ReferenceEquals(stdout, stderr) ? standardOutput : stderr.ToString();
            return Result<ProcessExecutionResult>.Success(
                new ProcessExecutionResult(process.ExitCode, standardOutput, standardError));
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

    /// <summary>Collects process output either fully in memory or into a log file plus a bounded in-memory tail.</summary>
    private sealed class OutputSink : IDisposable
    {
        private const int TailLines = 40;
        private readonly object _gate = new();
        private readonly StringBuilder _buffer = new();
        private readonly Queue<string> _tail = new();
        private readonly StreamWriter? _writer;

        public OutputSink(string? logPath)
        {
            if (string.IsNullOrWhiteSpace(logPath))
            {
                return;
            }

            string? directory = Path.GetDirectoryName(logPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            _writer = new StreamWriter(logPath, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            {
                AutoFlush = true
            };
        }

        public bool LogsToFile => _writer is not null;

        public void Append(string line)
        {
            lock (_gate)
            {
                if (_writer is null)
                {
                    _buffer.AppendLine(line);
                    return;
                }

                _writer.WriteLine(line);
                _tail.Enqueue(line);
                if (_tail.Count > TailLines)
                {
                    _tail.Dequeue();
                }
            }
        }

        public override string ToString()
        {
            lock (_gate)
            {
                return _writer is null ? _buffer.ToString() : string.Join(Environment.NewLine, _tail);
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _writer?.Dispose();
            }
        }
    }
}
