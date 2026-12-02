using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.DotNet.Frameworks;

/// <summary>
/// Dependency injection containers and dynamic proxies, whose generated frames sit between callers and the app's own code.
/// </summary>
public sealed class DependencyInjectionRules : StackingRuleSet
{
    public override string Platform => DotNetPlatform.PlatformName;
    public override string Name => "di";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule { Kind = FrameKind.Library, Prefixes = ["Castle.Proxies.", "Castle.DynamicProxy.", "Autofac.", "Ninject.", "SimpleInjector.", "Lamar.", "DryIoc.", "StructureMap.", "Scrutor."] }
    ];
}
