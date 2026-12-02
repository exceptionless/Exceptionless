using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.Java.Frameworks;

/// <summary>
/// Common libraries: dependency injection, AOP, Guava, Apache Commons, logging, metrics and validation.
/// </summary>
public sealed class LibraryRules : StackingRuleSet
{
    public override string Platform => JavaPlatform.PlatformName;
    public override string Name => "libraries";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule { Kind = FrameKind.Library, Prefixes = ["com.google.common.", "com.google.inject.", "dagger.", "org.aspectj.", "net.bytebuddy.", "org.objenesis.", "org.apache.commons.", "org.slf4j.", "ch.qos.logback.", "org.apache.logging.log4j.", "org.apache.log4j.", "io.micrometer.", "io.opentelemetry.", "org.hibernate.validator.", "io.github.resilience4j.", "net.jodah.failsafe.", "dev.failsafe.", "org.quartz.", "lombok."] }
    ];
}
