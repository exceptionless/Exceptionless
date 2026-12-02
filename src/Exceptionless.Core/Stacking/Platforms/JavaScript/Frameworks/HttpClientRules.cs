using System.Text.RegularExpressions;
using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.JavaScript.Frameworks;

/// <summary>
/// Axios and other HTTP clients: the error code and response status, so a timeout, a 401 and a 503 from the same call are separate stacks.
/// </summary>
public sealed partial class HttpClientRules : StackingRuleSet
{
    public override string Platform => JavaScriptPlatform.PlatformName;
    public override string Name => "http-clients";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new ErrorCodeRule { Key = "HttpStatus", Types = ["AxiosError", "HTTPError", "FetchError", "HttpErrorResponse", "HttpError"], Properties = ["status", "statusCode"] },
        new ErrorCodeRule { Key = "Code", Types = ["AxiosError", "FetchError", "RequestError", "TimeoutError"], Properties = ["code"], ValuePattern = ClientErrorCodeRegex() }
    ];

    [GeneratedRegex(@"^[A-Z][A-Z0-9_]{2,}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex ClientErrorCodeRegex();
}
