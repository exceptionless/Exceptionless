using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.DotNet.Frameworks;

/// <summary>
/// Azure, AWS and Google Cloud SDKs: library frames. Their error codes (ErrorCode, StatusCode) come from the platform's code rules.
/// </summary>
public sealed class CloudSdkRules : StackingRuleSet
{
    public override string Platform => DotNetPlatform.PlatformName;
    public override string Name => "cloud";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule { Kind = FrameKind.Library, Prefixes = ["Azure.", "Amazon.", "Google."] }
    ];
}
