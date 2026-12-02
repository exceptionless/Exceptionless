using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.Java.Frameworks;

/// <summary>
/// JDBC drivers, connection pools and data store clients.
/// </summary>
public sealed class DataDriverRules : StackingRuleSet
{
    public override string Platform => JavaPlatform.PlatformName;
    public override string Name => "data";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule { Kind = FrameKind.Library, Prefixes = ["org.postgresql.", "com.mysql.", "org.mariadb.", "oracle.jdbc.", "oracle.ucp.", "com.microsoft.sqlserver.", "org.h2.", "org.sqlite.", "org.hsqldb.", "org.apache.derby.", "com.zaxxer.hikari.", "org.apache.commons.dbcp2.", "com.mchange.", "redis.clients.", "io.lettuce.", "org.redisson.", "com.mongodb.", "org.mongodb.", "org.elasticsearch.", "co.elastic.", "com.datastax.", "org.apache.kafka.", "com.rabbitmq.", "software.amazon.awssdk.", "com.amazonaws.", "com.google.cloud.", "com.azure."] }
    ];
}
