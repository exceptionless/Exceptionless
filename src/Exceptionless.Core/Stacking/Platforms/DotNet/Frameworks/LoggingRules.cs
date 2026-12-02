using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.DotNet.Frameworks;

/// <summary>
/// Logging libraries and the Exceptionless client itself, which appear in traces of logged exceptions.
/// </summary>
public sealed class LoggingRules : StackingRuleSet
{
    public override string Platform => DotNetPlatform.PlatformName;
    public override string Name => "logging";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule { Kind = FrameKind.Library, Prefixes = ["Serilog.", "NLog.", "log4net.", "Exceptionless.ExceptionlessClient", "Exceptionless.EventBuilder", "Exceptionless.Extensions.", "Exceptionless.Plugins.", "Exceptionless.Logging."] }
    ];
}
