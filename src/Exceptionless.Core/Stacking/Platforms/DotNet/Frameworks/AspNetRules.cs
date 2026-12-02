using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.DotNet.Frameworks;

/// <summary>
/// ASP.NET Core and ASP.NET: classic ASP.NET wraps page errors in HttpUnhandledException, and API framework middleware sits between the server and the app's endpoints.
/// </summary>
public sealed class AspNetRules : StackingRuleSet
{
    public override string Platform => DotNetPlatform.PlatformName;
    public override string Name => "aspnet";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new WrapperErrorRule { Types = ["System.Web.HttpUnhandledException"] },
        new FrameRule { Kind = FrameKind.Library, Prefixes = ["Swashbuckle.", "Asp.Versioning.", "Hellang.Middleware.", "Ocelot.", "Yarp.", "FastEndpoints.", "Carter.", "ServiceStack."] }
    ];
}
