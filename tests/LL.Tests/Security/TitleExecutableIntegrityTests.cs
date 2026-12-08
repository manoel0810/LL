using LL.Core.Security;
using Xunit;

namespace LL.Tests.Security;

public sealed class TitleExecutableIntegrityTests
{
    private const string OtherSha = "0000000000000000000000000000000000000000000000000000000000000001";

    [Theory]
    [InlineData("e95020b2fa4a721db3df59fdecf75621730ac559d8835252f6c3b658d5a08993")]
    [InlineData("E95020B2FA4A721DB3DF59FDECF75621730AC559D8835252F6C3B658D5A08993")]
    [InlineData("  e95020b2fa4a721db3df59fdecf75621730ac559d8835252f6c3b658d5a08993 ")]
    public void Evaluate_KnownDigest_IsVerified(string sha)
    {
        TitleIntegrityReport report = TitleExecutableIntegrity.Evaluate("game.exe", sha);

        Assert.Equal(TitleIntegrityStatus.Verified, report.Status);
        Assert.False(report.RequiresTrustConfirmation);
        Assert.Equal(TitleExecutableIntegrity.KnownSha256, report.ActualSha256);
    }

    [Fact]
    public void Evaluate_OtherDigest_IsUnknownSourceAndNeedsConfirmation()
    {
        TitleIntegrityReport report = TitleExecutableIntegrity.Evaluate("game.exe", OtherSha);

        Assert.Equal(TitleIntegrityStatus.UnknownSource, report.Status);
        Assert.False(report.IsTrustedByUser);
        Assert.True(report.RequiresTrustConfirmation);
    }

    [Fact]
    public void Evaluate_OtherDigestTrustedByUser_StaysUnknownSourceButSkipsConfirmation()
    {
        TitleIntegrityReport report = TitleExecutableIntegrity.Evaluate("game.exe", OtherSha, [OtherSha.ToUpperInvariant()]);

        Assert.Equal(TitleIntegrityStatus.UnknownSource, report.Status);
        Assert.True(report.IsTrustedByUser);
        Assert.False(report.RequiresTrustConfirmation);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-hash")]
    [InlineData("e95020b2fa4a721db3df59fdecf75621730ac559d8835252f6c3b658d5a0899")]
    public void Evaluate_NoValidDigest_IsUnreadable(string? sha) =>
        Assert.Equal(TitleIntegrityStatus.Unreadable, TitleExecutableIntegrity.Evaluate("game.exe", sha).Status);
}
