using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.JavaScript.Frameworks;

/// <summary>
/// webpack, Vite, Turbopack, Parcel and React Refresh runtime frames, and the vendor bundles they split third-party
/// packages into.
/// </summary>
public sealed class BundlerRules : StackingRuleSet
{
    public override string Platform => JavaScriptPlatform.PlatformName;
    public override string Name => "bundlers";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule
        {
            Kind = FrameKind.Library,
            Paths = ["/webpack/bootstrap", "webpack/runtime/", "/@vite/client", "/.vite/deps/", "/@react-refresh", "/__vite", "/turbopack", "/@parcel/", "/parcel-runtime", "/@hmr"],
            FileNamePrefixes = ["vendor.", "vendor-", "vendors~", "vendors-", "vendors.", "vendors_"]
        }
    ];
}
