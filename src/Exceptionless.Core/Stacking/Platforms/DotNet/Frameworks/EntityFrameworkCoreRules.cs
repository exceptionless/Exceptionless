using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.DotNet.Frameworks;

/// <summary>
/// Entity Framework Core: DbUpdateException wraps the database provider's exception, so the stack is grouped by the
/// provider error (a unique key violation, a deadlock) instead of by the generic wrapper. Every save goes through the
/// app's DbContext, so its SaveChanges overrides are skipped and the stack is grouped by the code that saved.
/// </summary>
public sealed class EntityFrameworkCoreRules : StackingRuleSet
{
    public override string Platform => DotNetPlatform.PlatformName;
    public override string Name => "efcore";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new WrapperErrorRule { Types = ["Microsoft.EntityFrameworkCore.DbUpdateException"] },
        new FrameRule { Kind = FrameKind.Library, Suffixes = [".SaveChanges", ".SaveChangesAsync", "DataContext.SubmitChanges"] }
    ];
}
