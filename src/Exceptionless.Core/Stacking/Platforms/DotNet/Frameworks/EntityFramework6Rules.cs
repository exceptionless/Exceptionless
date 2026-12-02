using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.DotNet.Frameworks;

/// <summary>
/// Entity Framework 6: update and command exceptions wrap the database provider's exception.
/// </summary>
public sealed class EntityFramework6Rules : StackingRuleSet
{
    public override string Platform => DotNetPlatform.PlatformName;
    public override string Name => "ef6";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new WrapperErrorRule
        {
            Types =
            [
                "System.Data.Entity.Infrastructure.DbUpdateException",
                "System.Data.Entity.Core.UpdateException",
                "System.Data.Entity.Core.EntityCommandExecutionException"
            ]
        }
    ];
}
