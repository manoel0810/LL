using LL.Core.Setup;
using LL.Core.Updates;
using Xunit;

namespace LL.Tests.Core;

public sealed class FirstRunWizardPolicyTests
{
    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    public void ShouldShow_OnlyOnUnconfiguredFirstRun(bool completed, bool hasGamePath, bool hasRuntime, bool expected) =>
        Assert.Equal(expected, FirstRunWizardPolicy.ShouldShow(completed, hasGamePath, hasRuntime));

    [Fact]
    public void PickRecommendedRelease_PrefersLatestStableOverNewerPrerelease()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        LarpReleaseInfo older = Release("v1", now.AddDays(-10));
        LarpReleaseInfo latestStable = Release("v2", now.AddDays(-2));
        LarpReleaseInfo prerelease = Release("v3-beta", now, isPrerelease: true);

        Assert.Same(latestStable, FirstRunWizardPolicy.PickRecommendedRelease([prerelease, older, latestStable]));
    }

    [Fact]
    public void PickRecommendedRelease_FallsBackToPrereleaseOrNull()
    {
        LarpReleaseInfo beta = Release("v3-beta", DateTimeOffset.UtcNow, isPrerelease: true);

        Assert.Same(beta, FirstRunWizardPolicy.PickRecommendedRelease([beta]));
        Assert.Null(FirstRunWizardPolicy.PickRecommendedRelease([]));
    }

    [Fact]
    public void NextAndPrevious_WalkTheThreeSteps()
    {
        Assert.Equal(FirstRunWizardStep.LarpVersion, FirstRunWizardPolicy.Next(FirstRunWizardStep.GameLocation));
        Assert.Equal(FirstRunWizardStep.RecommendedSettings, FirstRunWizardPolicy.Next(FirstRunWizardStep.LarpVersion));
        Assert.Null(FirstRunWizardPolicy.Next(FirstRunWizardStep.RecommendedSettings));
        Assert.Null(FirstRunWizardPolicy.Previous(FirstRunWizardStep.GameLocation));
        Assert.Equal(FirstRunWizardStep.LarpVersion, FirstRunWizardPolicy.Previous(FirstRunWizardStep.RecommendedSettings));
    }

    private static LarpReleaseInfo Release(string tag, DateTimeOffset publishedAt, bool isPrerelease = false) =>
        new(tag, tag, publishedAt, string.Empty, [], isPrerelease);
}
