using System.Text.RegularExpressions;
using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.JavaScript.Frameworks;

/// <summary>
/// Next.js: framework, runtime and polyfill chunks, and the control-flow errors Next.js throws for redirects and not-found pages.
/// </summary>
public sealed partial class NextJsRules : StackingRuleSet
{
    public override string Platform => JavaScriptPlatform.PlatformName;
    public override string Name => "nextjs";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule
        {
            Kind = FrameKind.Library,
            Paths = ["/_next/static/chunks/framework", "/_next/static/chunks/main", "/_next/static/chunks/webpack", "/_next/static/chunks/polyfills", "/_next/static/chunks/react-refresh", "/next/dist/", "next-server/"]
        },
        new ErrorCodeRule { Key = "NextError", MessagePattern = NextErrorRegex() },
        new MessageRule { Pattern = NextErrorMessageRegex(), Replacement = "${code}" }
    ];

    [GeneratedRegex(@"^(?<code>NEXT_[A-Z_]+|DYNAMIC_SERVER_USAGE|BAILOUT_TO_CLIENT_SIDE_RENDERING)", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex NextErrorRegex();

    [GeneratedRegex(@"^(?<code>NEXT_[A-Z_]+|DYNAMIC_SERVER_USAGE|BAILOUT_TO_CLIENT_SIDE_RENDERING).*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex NextErrorMessageRegex();
}
