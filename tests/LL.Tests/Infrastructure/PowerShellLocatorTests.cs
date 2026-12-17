using LL.Core.Runtimes;
using LL.Infrastructure.System;
using Xunit;

namespace LL.Tests.Infrastructure;

public sealed class PowerShellLocatorTests
{
    private static readonly string Root = OperatingSystem.IsWindows() ? @"C:\" : "/";

    private static string P(params string[] parts) => Path.Combine([Root, .. parts]);

    [Fact]
    public void Pwsh_OnPathWinsOverTheInstallFolders()
    {
        string onPath = P("tools", "pwsh");
        Dictionary<string, string?> env = new()
        {
            ["PATH"] = string.Join(Path.PathSeparator, "relative", P("other"), onPath),
            ["ProgramFiles"] = P("Program Files")
        };
        HashSet<string> files = [Path.Combine(onPath, "pwsh.exe"), P("Program Files", "PowerShell", "7", "pwsh.exe"), Path.Combine("relative", "pwsh.exe")];

        string? found = PowerShellLocator.Find(RuntimeScriptShell.PowerShell7, k => env.GetValueOrDefault(k), files.Contains, P("Windows", "System32"));

        Assert.Equal(Path.Combine(onPath, "pwsh.exe"), found);
    }

    [Fact]
    public void Pwsh_FallsBackToProgramFilesThenTheStoreAlias()
    {
        Dictionary<string, string?> env = new() { ["ProgramFiles"] = P("Program Files"), ["LOCALAPPDATA"] = P("Users", "me", "AppData", "Local") };
        string store = P("Users", "me", "AppData", "Local", "Microsoft", "WindowsApps", "pwsh.exe");

        Assert.Equal(store, PowerShellLocator.Find(RuntimeScriptShell.PowerShell7, k => env.GetValueOrDefault(k), f => f == store, P("Windows", "System32")));
        Assert.Null(PowerShellLocator.Find(RuntimeScriptShell.PowerShell7, k => env.GetValueOrDefault(k), _ => false, P("Windows", "System32")));
    }

    [Fact]
    public void WindowsPowerShell_IsTheSystemOne()
    {
        string system = P("Windows", "System32");
        string expected = Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe");

        Assert.Equal(expected, PowerShellLocator.Find(RuntimeScriptShell.WindowsPowerShell, _ => null, f => f == expected, system));
    }
}
