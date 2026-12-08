using System.Diagnostics;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Infrastructure.System;

namespace LL.Infrastructure.Platform;

/// <summary>
/// Cross-platform OS shell integration for opening validated web links and revealing local directories.
/// </summary>
public sealed class PlatformShell : IPlatformShell
{
    private readonly IProcessExecutor _processExecutor;

    public PlatformShell(IProcessExecutor processExecutor)
    {
        ArgumentNullException.ThrowIfNull(processExecutor);
        _processExecutor = processExecutor;
    }

    public Task<Result> OpenUrlAsync(string url, CancellationToken cancellationToken = default)
    {
        if (!IsAllowedExternalUrl(url))
        {
            return Task.FromResult(Result.Failure("shell.invalid_url", "Only http:// and https:// URLs can be opened."));
        }

        return LaunchShellTargetAsync(url, cancellationToken);
    }

    public Task<Result> RevealPathAsync(string path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Task.FromResult(Result.Failure("shell.invalid_path", "Path cannot be empty."));
        }

        string fullPath = Path.GetFullPath(path);
        if (!Directory.Exists(fullPath) && !File.Exists(fullPath))
        {
            return Task.FromResult(Result.Failure("shell.path_not_found", $"Path '{fullPath}' does not exist."));
        }

        string directoryToOpen = File.Exists(fullPath)
            ? Path.GetDirectoryName(fullPath) ?? fullPath
            : fullPath;

        return LaunchShellTargetAsync(directoryToOpen, cancellationToken);
    }

    public static bool IsAllowedExternalUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private async Task<Result> LaunchShellTargetAsync(string target, CancellationToken cancellationToken)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using Process? proc = Process.Start(new ProcessStartInfo
                {
                    FileName = target,
                    UseShellExecute = true
                });
                return proc is not null
                    ? Result.Success()
                    : Result.Failure("shell.open_failed", $"Could not open '{target}'.");
            }

            string command = OperatingSystem.IsMacOS() ? "open" : "xdg-open";
            Result<ProcessExecutionResult> exec = await _processExecutor.RunAsync(
                new ProcessStartSpec(command, [target], Timeout: TimeSpan.FromSeconds(5)),
                cancellationToken: cancellationToken).ConfigureAwait(false);

            return exec.IsSuccess
                ? Result.Success()
                : Result.Failure(exec.Error!);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result.Failure("shell.open_failed", ex.Message);
        }
    }
}
