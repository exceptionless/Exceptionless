using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.Java.Frameworks;

/// <summary>
/// Test frameworks, so a failing test stacks by the test and the code under test.
/// </summary>
public sealed class TestingRules : StackingRuleSet
{
    public override string Platform => JavaPlatform.PlatformName;
    public override string Name => "testing";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule { Kind = FrameKind.Library, Prefixes = ["org.junit.", "junit.", "org.testng.", "org.mockito.", "org.assertj.", "org.hamcrest.", "org.spockframework.", "io.kotest.", "io.mockk.", "org.gradle.", "org.apache.maven.surefire."] }
    ];
}
