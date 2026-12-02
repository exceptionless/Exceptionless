using System.Text.RegularExpressions;
using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.JavaScript.Frameworks;

/// <summary>
/// Angular: framework, zone.js and RxJS frames, and runtime error codes (NG0100) that identify the problem.
/// </summary>
public sealed partial class AngularRules : StackingRuleSet
{
    public override string Platform => JavaScriptPlatform.PlatformName;
    public override string Name => "angular";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule
        {
            Kind = FrameKind.Library,
            Paths = ["/@angular/", "/zone.js/", "/rxjs/", "/rxjs@"],
            FileNamePrefixes = ["zone.js", "zone.min.js", "zone-evergreen", "zone-node", "polyfills.", "polyfills-"]
        },
        new ErrorCodeRule { Key = "AngularError", MessagePattern = ErrorCodeRegex() }
    ];

    [GeneratedRegex(@"\b(?<code>NG0\d{3,4})\b", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex ErrorCodeRegex();
}
