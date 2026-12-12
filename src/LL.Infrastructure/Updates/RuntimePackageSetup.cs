using LL.Core.Common;
using LL.Core.Runtimes;
using LL.Infrastructure.System;

namespace LL.Infrastructure.Updates;

/// <summary>
/// Runs a package's own setup step (<see cref="RuntimeSetupStep"/>), such as VODKA's <c>scripts/get-runtimes.ps1</c>
/// that downloads the Direct3D 12 Agility SDK and the upscaler runtimes its zip leaves out, or MiniXS's
/// <c>MiniXS.exe get-d3d12</c>. The script or program must sit inside the installation and comes from a package whose
/// SHA-256 LL verified; a script runs in Windows PowerShell, a program directly, both with the installation as working
/// folder. Nothing runs when the step's files already exist.
/// </summary>
public sealed class RuntimePackageSetup
{
    private static readonly TimeSpan SetupTimeout = TimeSpan.FromMinutes(20);

    private readonly IProcessExecutor _processExecutor;

    public RuntimePackageSetup(IProcessExecutor processExecutor)
    {
        ArgumentNullException.ThrowIfNull(processExecutor);
        _processExecutor = processExecutor;
    }

    /// <summary>True when the layout has no setup step or every file it creates is already there.</summary>
    public static bool IsComplete(string root, RuntimePackageLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return layout.Setup is not { } setup
            || setup.CompletedWhenFilesExist.All(f => File.Exists(Path.Combine(root, ToNativePath(f))));
    }

    public async Task<Result> EnsureAsync(
        string root,
        RuntimePackageLayout layout,
        IProgress<string>? outputLog = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(layout);

        if (layout.Setup is not { } setup || IsComplete(root, layout))
        {
            return Result.Success();
        }

        if (!OperatingSystem.IsWindows())
        {
            return Result.Failure(
                "runtime.setup_unsupported",
                $"This runtime needs '{setup.ScriptRelativePath}' to finish its installation, which only runs on Windows.");
        }

        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string script = Path.GetFullPath(Path.Combine(fullRoot, ToNativePath(setup.ScriptRelativePath)));
        if (!script.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(script))
        {
            return Result.Failure("runtime.setup_failed", $"The setup step '{setup.ScriptRelativePath}' is missing from the installation.");
        }

        // No trailing separator: "C:\dir\" would end the quoted argument with an escaped quote.
        string installDir = fullRoot.TrimEnd(Path.DirectorySeparatorChar);
        string[] scriptArguments = [.. setup.Arguments.Select(a => a == RuntimeSetupStep.InstallDirectoryToken ? installDir : a)];
        outputLog?.Report($"[LL] Finishing the installation: {setup.ScriptRelativePath} {string.Join(' ', scriptArguments)}");

        // A program step is the runtime itself (the parser only accepts one of the layout's executables), run directly;
        // a script step goes through Windows PowerShell.
        ProcessStartSpec spec = setup.RunsProgram
            ? new ProcessStartSpec(script, scriptArguments, fullRoot, Timeout: SetupTimeout)
            : new ProcessStartSpec(
                Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, .. scriptArguments],
                fullRoot,
                Timeout: SetupTimeout);

        Result<ProcessExecutionResult> run = await _processExecutor.RunAsync(spec, outputLog, cancellationToken).ConfigureAwait(false);
        if (run.IsFailure)
        {
            return Result.Failure("runtime.setup_failed", run.Error!.Message);
        }

        if (run.Value.ExitCode != 0)
        {
            // PowerShell puts the message on the first error line ("Join-Path : ..."), then position and category lines;
            // a program usually ends with its reason ("Error: ...").
            string reason = (setup.RunsProgram ? LastLine(run.Value.StandardError) : FirstLine(run.Value.StandardError))
                ?? LastLine(run.Value.StandardOutput)
                ?? $"exit code {run.Value.ExitCode}";
            return Result.Failure("runtime.setup_failed", reason);
        }

        return IsComplete(root, layout)
            ? Result.Success()
            : Result.Failure(
                "runtime.setup_failed",
                $"'{setup.ScriptRelativePath}' finished but {string.Join(", ", setup.CompletedWhenFilesExist)} is still missing.");
    }

    private static string? FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();

    private static string? LastLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();

    private static string ToNativePath(string relative) =>
        relative.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
}
