using System.Text.RegularExpressions;
using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.DotNet.Frameworks;

/// <summary>
/// gRPC: library frames, and the status code, which RpcException also prints in its message.
/// </summary>
public sealed partial class GrpcRules : StackingRuleSet
{
    public override string Platform => DotNetPlatform.PlatformName;
    public override string Name => "grpc";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule { Kind = FrameKind.Library, Prefixes = ["Grpc."] },
        new ErrorCodeRule { Key = "StatusCode", Types = ["Grpc.Core.RpcException"], MessagePattern = StatusCodeRegex() }
    ];

    [GeneratedRegex(@"StatusCode=""(?<code>\w+)""", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex StatusCodeRegex();
}
