using System.IO.Compression;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Configuration;
using LL.Core.Diagnostics;
using LL.Core.Localization;
using LL.Core.Presets;
using LL.Infrastructure.DependencyInjection;
using LL.Infrastructure.Diagnostics;
using LL.Infrastructure.Execution;
using LL.Infrastructure.Platform;
using LL.Infrastructure.System;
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
        string runtimeBin = Path.Combine(paths.GetRuntimeDirectory("amd-4.6"), "bin");
        Directory.CreateDirectory(runtimeBin);
        await File.WriteAllTextAsync(Path.Combine(runtimeBin, "larp.exe"), "stub");

        IProcessExecutor executor = Substitute.For<IProcessExecutor>();
        ProcessStartSpec? capturedSpec = null;
        executor.RunAsync(Arg.Do<ProcessStartSpec>(s => capturedSpec = s), Arg.Any<IProgress<string>?>(), Arg.Any<CancellationToken>())
            .Returns(Result<ProcessExecutionResult>.Success(new ProcessExecutionResult(0, "ok", string.Empty)));

        LarpRunnerOptions options = OperatingSystem.IsWindows()
            ? new LarpRunnerOptions()
            : new LarpRunnerOptions("/usr/bin/wine");

        LarpProcessRunner runner = new(executor, paths, options);
        LarpInvocationPlan plan = LarpConfigMapper.BuildInvocationPlan(LaunchProfile.Default, @"D:\Game\game.exe").Value;

        Result<int> result = await runner.RunAsync("amd-4.6", plan);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value);
        Assert.NotNull(capturedSpec);
        Assert.Equal(paths.DataDirectory, capturedSpec.EnvironmentVariables!["LARP_DATA_DIR"]);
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
