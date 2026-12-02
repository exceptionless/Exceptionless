using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.DotNet.Frameworks;

/// <summary>
/// Hangfire: job runner frames, and the exception Hangfire wraps job failures in.
/// </summary>
public sealed class HangfireRules : StackingRuleSet
{
    public override string Platform => DotNetPlatform.PlatformName;
    public override string Name => "hangfire";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule { Kind = FrameKind.Library, Prefixes = ["Hangfire."] },
        new WrapperErrorRule { Types = ["Hangfire.Server.JobPerformanceException"] }
    ];
}
