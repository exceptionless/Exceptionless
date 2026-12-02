using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.Java.Frameworks;

/// <summary>
/// Reactive and asynchronous runtimes: Project Reactor, RxJava, Netty and Vert.x. Their frames schedule and relay work.
/// </summary>
public sealed class ReactiveRules : StackingRuleSet
{
    public override string Platform => JavaPlatform.PlatformName;
    public override string Name => "reactive";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule { Kind = FrameKind.Library, Prefixes = ["reactor.", "io.reactivex.", "rx.", "io.netty.", "io.vertx.", "io.grpc.", "com.google.common.util.concurrent."] }
    ];
}
