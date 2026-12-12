using LL.Core.Diagnostics;
using LL.Core.Hardware;
using LL.Core.Runtimes;
using LL.Core.Updates;
using LL.Infrastructure.Diagnostics;
using Sentry;
using Sentry.Protocol;
using Xunit;

namespace LL.Tests.Diagnostics;

/// <summary>
/// Anonymous error reports: what the sanitizer removes, what the context says and what leaves in a Sentry event.
/// None of these tests starts the SDK, so nothing is ever sent from a test run.
/// </summary>
public sealed class ErrorReportingTests
{
    private const string User = "manoel";
    private const string Home = @"C:\Users\manoel";

    [Theory]
    [InlineData(@"Could not find file 'C:\Users\manoel\AppData\Local\LL\settings.json'.", @"Could not find file '<HOME>\AppData\Local\LL\settings.json'.")]
    [InlineData(@"Access to the path 'E:\Jogos\Meu GTA\game_scarlett_master.exe' is denied.", "Access to the path '<PATH>/game_scarlett_master.exe' is denied.")]
    [InlineData(@"at LL.App.X() in D:\a\LL\src\LL.App\X.cs:line 42", "at LL.App.X() in <PATH>/X.cs:line 42")]
    [InlineData("Sent by manoel from manoel@example.com", "Sent by <USER> from <EMAIL>")]
    [InlineData("Missing /home/manoel/.local/share/LL/runtimes/larp.exe", "Missing <PATH>/larp.exe")]
    [InlineData("Plain message with no paths", "Plain message with no paths")]
    public void Sanitizer_RemovesNamesHomePathsAndEmails(string raw, string expected)
    {
        Assert.Equal(expected, ErrorReportSanitizer.Sanitize(raw, User, Home));
    }

    [Fact]
    public void Sanitizer_LeavesShortUserNamesAlone_SoOrdinaryWordsSurvive()
    {
        Assert.Equal("a value at a time", ErrorReportSanitizer.Sanitize("a value at a time", "a", null));
    }

    [Fact]
    public void Context_ManagedInstallationGivesItsTag_LocalFolderOnlySaysLocal()
    {
        HardwareProfile hardware = new(HostOs.Windows, "cpu", 16, 32768, 0, "NVIDIA GeForce RTX 4070", GpuVendor.Nvidia, GpuArchitecture.Unknown, 12288, null, null, true);
        LocalLarpInstallation managed = new("larpcity/windows-nvidia/v1.3.0", "LarpCity v1.3.0", @"C:\ws\runtimes\x", @"C:\ws\runtimes\x\bin\larp.exe", "", "", IsManaged: true, RuntimeId: RuntimeIds.LarpCity, ChannelId: "windows-nvidia");
        LocalLarpInstallation local = managed with { Id = "ext-1", DisplayName = "Pasta do Manoel", IsManaged = false };

        ErrorReportContext fromManaged = ErrorReportContext.From("0.5.0", "Windows 11", hardware, managed);
        ErrorReportContext fromLocal = ErrorReportContext.From("0.5.0", "Windows 11", null, local);

        Assert.Equal(("Nvidia", "NVIDIA GeForce RTX 4070", "larpcity", "v1.3.0", "windows-nvidia"),
            (fromManaged.GpuVendor, fromManaged.GpuModel, fromManaged.RuntimeId, fromManaged.RuntimeVersion, fromManaged.RuntimeChannel));
        Assert.Equal("local", fromLocal.RuntimeVersion);
        Assert.Null(fromLocal.GpuVendor);
        Assert.DoesNotContain(ErrorReportPreview.Fields(fromLocal), f => f.Value.Contains("Manoel", StringComparison.Ordinal));
    }

    [Fact]
    public void Scrub_DropsMachineAndUserAndCutsPathsInMessagesAndFrames()
    {
        SentryEvent e = new()
        {
            ServerName = "MANOEL-PC",
            User = new SentryUser { Id = "install-id", Username = User, IpAddress = "10.0.0.2" },
            Message = new SentryMessage { Formatted = @"Failed reading C:\Users\manoel\x.json" },
            SentryExceptions =
            [
                new SentryException
                {
                    Type = "System.IO.IOException",
                    Value = @"The file 'E:\Games\GTA\game.exe' is in use by manoel",
                    Stacktrace = new SentryStackTrace { Frames = [new SentryStackFrame { AbsolutePath = @"C:\Users\manoel\src\LL\File.cs", FileName = "File.cs" }] }
                }
            ]
        };
        e.Contexts.Device.Name = "MANOEL-PC";

        SentryEvent scrubbed = SentryErrorReporter.Scrub(e, User, Home);

        Assert.Null(scrubbed.ServerName);
        Assert.Null(scrubbed.User.Id);
        Assert.Null(scrubbed.User.Username);
        Assert.Null(scrubbed.User.IpAddress);
        Assert.Null(scrubbed.Contexts.Device.Name);
        Assert.Equal(@"Failed reading <HOME>\x.json", scrubbed.Message!.Formatted);
        SentryException exception = Assert.Single(scrubbed.SentryExceptions!);
        Assert.Equal("The file '<PATH>/game.exe' is in use by <USER>", exception.Value);
        Assert.Equal(@"<HOME>\src\LL\File.cs", Assert.Single(exception.Stacktrace!.Frames).AbsolutePath);
    }

    [Fact]
    public void Reporter_WhileOff_SendsNothingAndTurningOffDeletesTheQueue()
    {
        string cache = Path.Combine(Path.GetTempPath(), $"ll-reports-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cache);
        File.WriteAllText(Path.Combine(cache, "queued.envelope"), "{}");
        using SentryErrorReporter reporter = new(new ErrorReportingOptions(Dsn: string.Empty, CacheDirectory: cache));

        reporter.ReportException(new InvalidOperationException("boom"), "test");
        reporter.ReportRuntimeExit(new RuntimeExitReport(1, "unknown"));
        reporter.SetEnabled(false);

        Assert.False(reporter.IsEnabled);
        Assert.False(Directory.Exists(cache));
    }
}
