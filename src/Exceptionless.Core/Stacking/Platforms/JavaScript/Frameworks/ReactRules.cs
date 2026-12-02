using System.Text.RegularExpressions;
using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.JavaScript.Frameworks;

/// <summary>
/// React: renderer and scheduler frames, and production error codes ("Minified React error #418") that identify the problem when the message is minified.
/// </summary>
public sealed partial class ReactRules : StackingRuleSet
{
    public override string Platform => JavaScriptPlatform.PlatformName;
    public override string Name => "react";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule
        {
            Kind = FrameKind.Library,
            Paths = ["/react-dom/", "/react-dom@", "/react-reconciler/", "/scheduler/", "/react/cjs/", "react-dom.production", "react-dom.development", "react-dom-client.", "react.production", "react.development", "/react-server-dom-", "react-jsx-runtime", "react-jsx-dev-runtime"]
        },
        new ErrorCodeRule { Key = "ReactError", MessagePattern = MinifiedErrorRegex() },
        new MessageRule { Pattern = MinifiedErrorMessageRegex(), Replacement = "Minified React error #${code}" },
        new ComponentStackRule { DataKey = "@component_stack", LinePattern = ComponentRegex() }
    ];

    // "at Button (https://app/Button.tsx:10:5)" (React 18+) or "in Button (at Button.js:10)". Host elements like "div"
    // are lowercase and skipped.
    // Firefox and Safari print "CartSummary@https://app/assets/index.js:1:2".
    [GeneratedRegex(@"^\s*(?:(?:at|in)\s+(?<component>[A-Z][\w$]*)(?:\s|$)|(?<component>[A-Z][\w$]*)@)", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex ComponentRegex();

    [GeneratedRegex(@"Minified React error #(?<code>\d+)", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex MinifiedErrorRegex();

    [GeneratedRegex(@"^.*?Minified React error #(?<code>\d+).*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex MinifiedErrorMessageRegex();
}
