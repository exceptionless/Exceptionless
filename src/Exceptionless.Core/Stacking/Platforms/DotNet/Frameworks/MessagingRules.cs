using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.DotNet.Frameworks;

/// <summary>
/// Message buses and brokers: consumer pipeline frames.
/// </summary>
public sealed class MessagingRules : StackingRuleSet
{
    public override string Platform => DotNetPlatform.PlatformName;
    public override string Name => "messaging";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule
        {
            Kind = FrameKind.Library,
            Prefixes = ["MassTransit.", "NServiceBus.", "Rebus.", "RabbitMQ.Client.", "Confluent.Kafka.", "DotNetCore.CAP.", "EasyNetQ.", "Akka."]
        }
    ];
}
