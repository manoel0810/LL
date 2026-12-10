using System.IO.Compression;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Diagnostics;
using LL.Core.Localization;
using LL.Core.Presets;
using LL.Core.Updates;
using LL.Infrastructure.DependencyInjection;
using LL.Infrastructure.Diagnostics;
using LL.Infrastructure.Execution;
using LL.Infrastructure.Platform;
using LL.Infrastructure.System;
using LL.Infrastructure.Updates;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace LL.Tests.Infrastructure;

public sealed class ExecutionDiagnosticsAndShellTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ll-exec-test-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task LogBundler_CreateSanitizedBundle_RedactsUserNameAndProfilePath()
    {
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        Directory.CreateDirectory(paths.LogsDirectory);
        Directory.CreateDirectory(paths.DataDirectory);

        string user = Environment.UserName;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        await File.WriteAllTextAsync(
            Path.Combine(paths.LogsDirectory, "larp.log"),
            $"Loaded profile for {user} at {home}\\games\\title");
        await File.WriteAllTextAsync(
            Path.Combine(paths.DataDirectory, "options.ini"),
            "stream_budget = default");

        LogBundler bundler = new(paths);
        string outDir = Path.Combine(_tempDir, "exports");

        Result<string> result = await bundler.CreateSanitizedBundleAsync(outDir);

        Assert.True(result.IsSuccess);
        Assert.True(File.Exists(result.Value));

        using ZipArchive zip = ZipFile.OpenRead(result.Value);
        ZipArchiveEntry? logEntry = zip.GetEntry("logs/larp.log");
        Assert.NotNull(logEntry);

        using StreamReader reader = new(logEntry.Open());
        string sanitized = await reader.ReadToEndAsync();
        Assert.DoesNotContain(user, sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<HOME>", sanitized, StringComparison.Ordinal);
        Assert.Contains("<USER>", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LarpProcessRunner_ValidRuntime_InjectsDataDirAndInvocationPlan()
    {
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        string runtimeRoot = paths.GetRuntimeDirectory("amd-4.6");
        string runtimeBin = Path.Combine(runtimeRoot, "bin");
        Directory.CreateDirectory(runtimeBin);
        await File.WriteAllTextAsync(Path.Combine(runtimeBin, "larp.exe"), "stub");
        string title = await CreateTitleExecutableAsync();

        IProcessExecutor executor = Substitute.For<IProcessExecutor>();
        ProcessStartSpec? capturedSpec = null;
        executor.RunAsync(Arg.Do<ProcessStartSpec>(s => capturedSpec = s), Arg.Any<IProgress<string>?>(), Arg.Any<CancellationToken>())
            .Returns(Result<ProcessExecutionResult>.Success(new ProcessExecutionResult(0, "ok", string.Empty)));

        LarpProcessRunner runner = new(executor, paths, CreateRunnerOptions());
        LarpInvocationPlan plan = LarpConfigMapper.BuildInvocationPlan(LaunchProfile.Default, Path.GetDirectoryName(title)!).Value;

        Result<LarpRunOutcome> result = await runner.RunAsync("amd-4.6", plan);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.ExitCode);
        Assert.Null(result.Value.LastErrorLine);
        Assert.NotNull(capturedSpec);
        Assert.Equal(paths.DataDirectory, capturedSpec.EnvironmentVariables!["LARP_DATA_DIR"]);
        Assert.Equal(Path.Combine(runtimeBin, "dlss"), capturedSpec.EnvironmentVariables["LARP_DLSS_PATH"]);
        Assert.Equal(Path.Combine(runtimeBin, "fsr"), capturedSpec.EnvironmentVariables["LARP_FSR_PATH"]);
        Assert.Equal(runtimeRoot, capturedSpec.WorkingDirectory);
        Assert.Equal("LARP_", capturedSpec.ClearInheritedEnvironmentPrefix);
        Assert.Equal(Path.Combine(paths.LogsDirectory, "play.log"), capturedSpec.OutputLogPath);
        Assert.Contains(title, capturedSpec.Arguments);
    }

    [Fact]
    public async Task LarpProcessRunner_ExternalPackage_MirrorsUpstreamLaunchScriptWithSharedSaves()
    {
        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        string root = Path.Combine(_tempDir, "larp-amd-fix-4.2");
        Directory.CreateDirectory(Path.Combine(root, "bin", "shader-replace"));
        await File.WriteAllTextAsync(Path.Combine(root, "bin", "larp.exe"), "stub");
        await File.WriteAllTextAsync(Path.Combine(root, "BUILD.txt"), "larp.exe tag amd-4.6");
        await File.WriteAllTextAsync(Path.Combine(root, "options.ini"), "frame_rate = 60\namd_leave_out = default\ngpu_debug = on\n");
        string title = await CreateTitleExecutableAsync();

        LarpRuntimeManager manager = new(paths);
        Result<LocalLarpInstallation> registered = await manager.RegisterExternalInstallationAsync(root);
        Assert.True(registered.IsSuccess);

        IProcessExecutor executor = Substitute.For<IProcessExecutor>();
        ProcessStartSpec? capturedSpec = null;
        executor.RunAsync(Arg.Do<ProcessStartSpec>(s => capturedSpec = s), Arg.Any<IProgress<string>?>(), Arg.Any<CancellationToken>())
            .Returns(Result<ProcessExecutionResult>.Success(new ProcessExecutionResult(
                1,
                "\u001b[2m2026-12-08T01:57:38Z\u001b[0m INFO starting\nError: reading A:\\Game\n\nCaused by:\n    Access denied. (os error 5)",
                string.Empty)));

        LarpProcessRunner runner = new(executor, paths, CreateRunnerOptions(), manager);
        LarpInvocationPlan plan = LarpConfigMapper.BuildInvocationPlan(LaunchProfile.Default, title).Value;

        Result<LarpRunOutcome> result = await runner.RunAsync(registered.Value.Id, plan);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.ExitCode);
        Assert.Equal(@"Error: reading A:\Game", result.Value.LastErrorLine);
        Assert.Equal(Path.Combine(root, "logs", "play.log"), result.Value.LogFilePath);

        Assert.NotNull(capturedSpec);
        IReadOnlyDictionary<string, string> env = capturedSpec.EnvironmentVariables!;
        Assert.Equal(paths.DataDirectory, env["LARP_DATA_DIR"]); // saves are shared by every runtime
        Assert.Equal(Path.Combine(root, "cache"), env["LARP_CACHE_DIR"]);
        Assert.Equal("60", env["LARP_FRAME_RATE"]);
        Assert.Equal("1", env["LARP_D3D12_DRED"]);
        Assert.False(env.ContainsKey("LARP_AMD_LEAVE_OUT"));
        Assert.Equal(root, capturedSpec.WorkingDirectory);
        Assert.True(Directory.Exists(Path.Combine(root, "cache")));
    }

    [Fact]
    public async Task LarpProcessRunner_GameFolderWithoutTitleExe_FailsBeforeStartingLarp()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // The title check only applies to native Windows launches.
        }

        WorkspacePaths paths = new(Path.Combine(_tempDir, "app"), Path.Combine(_tempDir, "ws"));
        string runtimeBin = Path.Combine(paths.GetRuntimeDirectory("amd-4.6"), "bin");
        Directory.CreateDirectory(runtimeBin);
        await File.WriteAllTextAsync(Path.Combine(runtimeBin, "larp.exe"), "stub");
        string emptyGameDir = Path.Combine(_tempDir, "not-a-game");
        Directory.CreateDirectory(emptyGameDir);

        IProcessExecutor executor = Substitute.For<IProcessExecutor>();
        LarpProcessRunner runner = new(executor, paths, CreateRunnerOptions());
        LarpInvocationPlan plan = LarpConfigMapper.BuildInvocationPlan(LaunchProfile.Default, emptyGameDir).Value;

        Result<LarpRunOutcome> result = await runner.RunAsync("amd-4.6", plan);

        Assert.True(result.IsFailure);
        Assert.Equal("runner.title_not_found", result.Error?.Code);
        await executor.DidNotReceiveWithAnyArgs().RunAsync(default!, default, default);
    }

    [Fact]
    public async Task SystemProcessExecutor_OutputLogPath_WritesLinesAndKeepsTail()
    {
        string logPath = Path.Combine(_tempDir, "logs", "play.log");
        IProgress<int> pidProbe = Substitute.For<IProgress<int>>();
        ProcessStartSpec spec = OperatingSystem.IsWindows()
            ? new ProcessStartSpec("cmd.exe", ["/c", "echo first&& echo Error: second 1>&2&& exit 3"], OutputLogPath: logPath, ProcessStarted: pidProbe)
            : new ProcessStartSpec("/bin/sh", ["-c", "echo first; echo 'Error: second' 1>&2; exit 3"], OutputLogPath: logPath, ProcessStarted: pidProbe);

        Result<ProcessExecutionResult> result = await new SystemProcessExecutor().RunAsync(spec);

        Assert.True(result.IsSuccess);
        Assert.Equal(3, result.Value.ExitCode);
        string log = await File.ReadAllTextAsync(logPath);
        Assert.Contains("first", log, StringComparison.Ordinal);
        Assert.Contains("Error: second", log, StringComparison.Ordinal);
        Assert.Contains("Error: second", result.Value.StandardOutput, StringComparison.Ordinal);
        pidProbe.Received(1).Report(Arg.Is<int>(static pid => pid > 0));
    }

    private static LarpRunnerOptions CreateRunnerOptions() =>
        OperatingSystem.IsWindows() ? new LarpRunnerOptions() : new LarpRunnerOptions("/usr/bin/wine");

    private async Task<string> CreateTitleExecutableAsync()
    {
        string gameDir = Path.Combine(_tempDir, "game");
        Directory.CreateDirectory(gameDir);
        string title = Path.Combine(gameDir, LarpConfigMapper.TitleExecutableName);
        await File.WriteAllTextAsync(title, "stub");
        return title;
    }

    [Theory]
    [InlineData("https://github.com/iceboerg00/larp-amd", true)]
    [InlineData("http://localhost:8080", true)]
    [InlineData("file:///C:/Windows/System32/cmd.exe", false)]
    [InlineData("powershell:Invoke-Expression", false)]
    [InlineData("javascript:alert(1)", false)]
    public void PlatformShell_IsAllowedExternalUrl_RejectsUnsafeSchemes(string url, bool expected)
    {
        Assert.Equal(expected, PlatformShell.IsAllowedExternalUrl(url));
    }

    [Fact]
    public void AddLlServices_RegistersAllCoreAndInfrastructureContracts()
    {
        ServiceCollectionStub services = new();
        WorkspacePaths paths = new(_tempDir, _tempDir);

        services.AddLlServices(paths);

        Assert.Contains(services, static d => d.ServiceType == typeof(IHardwareDetector));
        Assert.Contains(services, static d => d.ServiceType == typeof(IConfigSerializer));
        Assert.Contains(services, static d => d.ServiceType == typeof(ILocaleLoader));
        Assert.Contains(services, static d => d.ServiceType == typeof(ILocalizationService));
        Assert.Contains(services, static d => d.ServiceType == typeof(ISmartPresetEngine));
        Assert.Contains(services, static d => d.ServiceType == typeof(ICrashAdvisor));
        Assert.Contains(services, static d => d.ServiceType == typeof(ILarpRuntimeManager));
        Assert.Contains(services, static d => d.ServiceType == typeof(ILarpUpdateService));
        Assert.Contains(services, static d => d.ServiceType == typeof(ISelfUpdateService));
        Assert.Contains(services, static d => d.ServiceType == typeof(ILarpProcessRunner));
        Assert.Contains(services, static d => d.ServiceType == typeof(ILogBundler));
        Assert.Contains(services, static d => d.ServiceType == typeof(IPlatformShell));
    }

    private sealed class ServiceCollectionStub : List<ServiceDescriptor>, IServiceCollection
    {
    }
}
