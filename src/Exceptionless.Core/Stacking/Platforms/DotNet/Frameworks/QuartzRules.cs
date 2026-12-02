using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.DotNet.Frameworks;

/// <summary>
/// Quartz.NET: scheduler frames, and the exception jobs wrap failures in.
/// </summary>
public sealed class QuartzRules : StackingRuleSet
{
    public override string Platform => DotNetPlatform.PlatformName;
    public override string Name => "quartz";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule { Kind = FrameKind.Library, Prefixes = ["Quartz."] },
        new WrapperErrorRule { Types = ["Quartz.JobExecutionException"] }
    ];
}
