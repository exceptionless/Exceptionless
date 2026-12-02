using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.JavaScript.Frameworks;

/// <summary>
/// Vue and Nuxt: runtime, router and store frames.
/// </summary>
public sealed class VueRules : StackingRuleSet
{
    public override string Platform => JavaScriptPlatform.PlatformName;
    public override string Name => "vue";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule
        {
            Kind = FrameKind.Library,
            Paths = ["/@vue/", "/vue/dist/", "vue.runtime.", "vue.esm", "/vue-router/", "/vue-router.", "/pinia/", "/vuex/", "/nuxt/dist/", "/@nuxt/"]
        }
    ];
}
