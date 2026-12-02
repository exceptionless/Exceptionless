using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.Java.Frameworks;

/// <summary>
/// Servlet containers, web servers and the request pipeline around a controller.
/// </summary>
public sealed class ServerRules : StackingRuleSet
{
    public override string Platform => JavaPlatform.PlatformName;
    public override string Name => "servers";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule { Kind = FrameKind.Library, Prefixes = ["org.apache.catalina.", "org.apache.coyote.", "org.apache.tomcat.", "org.eclipse.jetty.", "io.undertow.", "org.glassfish.", "org.jboss.", "org.wildfly.", "jakarta.servlet.", "jakarta.ws.rs.", "jakarta.inject.", "jakarta.enterprise.", "jakarta.validation.", "jakarta.transaction.", "org.apache.cxf.", "com.sun.jersey."] }
    ];
}
