using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.JavaScript.Frameworks;

/// <summary>
/// Svelte and SvelteKit: runtime and client router frames.
/// </summary>
public sealed class SvelteRules : StackingRuleSet
{
    public override string Platform => JavaScriptPlatform.PlatformName;
    public override string Name => "svelte";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule
        {
            Kind = FrameKind.Library,
            Paths = ["/svelte/src/internal/", "/svelte/internal/", "/@sveltejs/kit/", "/.svelte-kit/runtime/", "/svelte/src/runtime/"]
        }
    ];
}
