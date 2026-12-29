using Exceptionless.Core.Models;
using Exceptionless.Core.Stacking;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Stacking;

public sealed class PreviousStackingSettingsTests : TestWithLoggingBase
{
    private static readonly DateTime _changedUtc = new(2030, 1, 15, 12, 0, 0, DateTimeKind.Utc);

    public PreviousStackingSettingsTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void KeepPreviousStackingSettings_MoreChangesThanTheMaximum_KeepsTheNewestFirst()
    {
        // Arrange
        var project = CreateProject();

        // Act
        for (int change = 1; change <= PreviousStackingSettingsExtensions.MaximumCount + 2; change++)
            ChangeRules(project, $"rules {change}", _changedUtc.AddHours(change));

        // Assert
        Assert.Equal(["rules 6", "rules 5", "rules 4", "rules 3", "rules 2"], project.PreviousStackingSettings!.Select(s => s.Rules));
    }

    [Fact]
    public void KeepPreviousStackingSettings_SavedWhileTyping_KeepsOnlyTheSettingsInUseBefore()
    {
        // Arrange
        var project = CreateProject();
        project.StackingRules = "original";

        // Act
        for (int change = 1; change <= 10; change++)
            ChangeRules(project, $"draft {change}", _changedUtc.AddSeconds(change));

        // Assert
        Assert.Equal("original", Assert.Single(project.PreviousStackingSettings!).Rules);
    }

    [Fact]
    public void KeepPreviousStackingSettings_SwitchingBetweenTwoRules_KeepsEachOnce()
    {
        // Arrange
        var project = CreateProject();
        project.StackingRules = "first";

        // Act
        ChangeRules(project, "second", _changedUtc.AddHours(1));
        ChangeRules(project, "first", _changedUtc.AddHours(2));
        ChangeRules(project, "second", _changedUtc.AddHours(3));

        // Assert
        Assert.Equal(["first", "second"], project.PreviousStackingSettings!.Select(s => s.Rules));
    }

    [Theory]
    [InlineData(StackingVersions.Platform, "same")]
    [InlineData(StackingVersions.Legacy, "changed")]
    public void KeepPreviousStackingSettings_ChangeThatDoesNotMoveErrors_KeepsNothing(int version, string rules)
    {
        // Arrange
        var project = CreateProject();
        project.StackingVersion = version;
        project.StackingRules = "same";

        // Act
        bool kept = ChangeRules(project, rules, _changedUtc);

        // Assert
        Assert.False(kept);
        Assert.Null(project.PreviousStackingSettings);
    }

    [Fact]
    public void GetPreviousStackingSettings_ProjectSavedBeforeTheSettingExisted_IsEmpty()
    {
        // Arrange
        var project = CreateProject();

        // Act
        var settings = project.GetPreviousStackingSettings(_changedUtc);

        // Assert
        Assert.Empty(settings);
    }

    private static bool ChangeRules(Project project, string rules, DateTime utcNow)
    {
        var previous = project.GetStackingSettings(utcNow);
        project.StackingRules = rules;
        return project.KeepPreviousStackingSettings(previous);
    }

    private static Project CreateProject() => new() { StackingVersion = StackingVersions.Platform };
}
