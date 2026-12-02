using System.Text.RegularExpressions;
using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.JavaScript.Frameworks;

/// <summary>
/// AngularJS 1.x: framework frames, error codes like [$injector:modulerr], and unhandled promise rejections, whose message embeds the rejected value.
/// </summary>
public sealed partial class AngularJsRules : StackingRuleSet
{
    public override string Platform => JavaScriptPlatform.PlatformName;
    public override string Name => "angularjs";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule { Kind = FrameKind.Library, Paths = ["/angular.js", "/angular.min.js", "/angular-route", "/angular-ui-router", "/angular-animate", "/angular-resource", "/angular-sanitize"] },
        new ErrorCodeRule { Key = "AngularJSError", MessagePattern = ErrorCodeRegex() },
        new MessageRule { Pattern = UnhandledRejectionRegex(), Replacement = "Possibly unhandled rejection", SubmissionMethods = ["$exceptionHandler"] }
    ];

    // minErr messages: "[$injector:modulerr] Failed to instantiate module app ... http://errors.angularjs.org/1.8.2/$injector/modulerr?p0=...".
    // The errors.angularjs.org link keeps other bracketed messages ("[vite:css] ...") from matching.
    [GeneratedRegex(@"^\[(?<code>\$?\w+:\w+)\][\s\S]*errors\.angularjs\.org", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex ErrorCodeRegex();

    [GeneratedRegex(@"^Possibly unhandled rejection\b.*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex UnhandledRejectionRegex();
}
