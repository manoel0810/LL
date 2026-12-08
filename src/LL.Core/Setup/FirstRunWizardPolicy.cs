using LL.Core.Updates;

namespace LL.Core.Setup;

/// <summary>Steps of the optional first-run setup wizard, in order.</summary>
public enum FirstRunWizardStep
{
    GameLocation = 0,
    LarpVersion = 1,
    RecommendedSettings = 2
}

/// <summary>Pure rules for when the first-run wizard appears and which <c>larp</c> release it suggests.</summary>
public static class FirstRunWizardPolicy
{
    public const int StepCount = 3;

    /// <summary>
    /// Shows the wizard only on a real first run: never after it was finished or dismissed, and not for
    /// users who already configured the game path or a <c>larp</c> runtime before the wizard existed.
    /// </summary>
    public static bool ShouldShow(bool wizardCompleted, bool hasGamePath, bool hasActiveRuntime) =>
        !wizardCompleted && !hasGamePath && !hasActiveRuntime;

    /// <summary>Latest stable release by publish date; falls back to the latest prerelease when no stable one exists.</summary>
    public static LarpReleaseInfo? PickRecommendedRelease(IReadOnlyList<LarpReleaseInfo> releases)
    {
        ArgumentNullException.ThrowIfNull(releases);

        return releases.Where(static r => !r.IsPrerelease).MaxBy(static r => r.PublishedAt)
            ?? releases.MaxBy(static r => r.PublishedAt);
    }

    public static FirstRunWizardStep? Next(FirstRunWizardStep step) =>
        step < FirstRunWizardStep.RecommendedSettings ? step + 1 : null;

    public static FirstRunWizardStep? Previous(FirstRunWizardStep step) =>
        step > FirstRunWizardStep.GameLocation ? step - 1 : null;
}
