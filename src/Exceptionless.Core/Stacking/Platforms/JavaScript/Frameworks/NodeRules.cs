using System.Text.RegularExpressions;
using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.JavaScript.Frameworks;

/// <summary>
/// Node.js: core modules in old Node versions ("events.js", "internal/"), and system error codes (ENOENT, ECONNREFUSED, ERR_INVALID_ARG_TYPE) that tell errors of one type apart.
/// </summary>
public sealed partial class NodeRules : StackingRuleSet
{
    public override string Platform => JavaScriptPlatform.PlatformName;
    public override string Name => "node";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule { Kind = FrameKind.Library, FilePrefixes = ["events.js", "timers.js", "net.js", "fs.js", "_stream_", "_http_", "domain.js", "module.js", "loader.js"] },
        new ErrorCodeRule { Key = "Code", Properties = ["code"], ValuePattern = SystemErrorCodeRegex() }
    ];

    [GeneratedRegex(@"^(?:E[A-Z0-9]{2,}|ERR_[A-Z0-9_]+)$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex SystemErrorCodeRegex();
}
