using LL.Core.Diagnostics;
using Xunit;

namespace LL.Tests.Diagnostics;

public sealed class ConsoleTextTests
{
    [Theory]
    [InlineData("\u001b[2m2026-12-08T01:57:38Z\u001b[0m \u001b[32m INFO\u001b[0m larp: starting  ", "2026-12-08T01:57:38Z  INFO larp: starting")]
    [InlineData("\u001b]0;larp\u0007plain", "plain")]
    [InlineData("no escapes", "no escapes")]
    [InlineData(null, "")]
    public void StripAnsi_RemovesEscapeSequences(string? input, string expected) =>
        Assert.Equal(expected, ConsoleText.StripAnsi(input));
}
