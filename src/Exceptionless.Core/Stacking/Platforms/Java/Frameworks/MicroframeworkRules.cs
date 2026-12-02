using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.Java.Frameworks;

/// <summary>
/// Micronaut, Quarkus, Helidon, Dropwizard, Ktor, Javalin, Play and Akka.
/// </summary>
public sealed class MicroframeworkRules : StackingRuleSet
{
    public override string Platform => JavaPlatform.PlatformName;
    public override string Name => "microframeworks";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule { Kind = FrameKind.Library, Prefixes = ["io.micronaut.", "io.quarkus.", "io.smallrye.", "io.helidon.", "io.dropwizard.", "io.ktor.", "io.javalin.", "play.", "akka.", "org.apache.pekko.", "spark.", "org.http4s.", "zio.", "cats.effect."] }
    ];
}
