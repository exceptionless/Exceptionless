using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.DotNet.Frameworks;

/// <summary>
/// MediatR and similar in-process mediators: pipeline behavior frames.
/// </summary>
public sealed class MediatRRules : StackingRuleSet
{
    public override string Platform => DotNetPlatform.PlatformName;
    public override string Name => "mediatr";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule { Kind = FrameKind.Library, Prefixes = ["MediatR.", "Mediator.", "Wolverine.", "Paramore."] }
    ];
}
