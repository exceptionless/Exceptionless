using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.DotNet.Frameworks;

/// <summary>
/// ADO.NET providers, ORMs and data stores outside the System and Microsoft namespaces. Their error numbers and SQL states come from the platform's code rules.
/// </summary>
public sealed class DataProviderRules : StackingRuleSet
{
    public override string Platform => DotNetPlatform.PlatformName;
    public override string Name => "data";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule
        {
            Kind = FrameKind.Library,
            Prefixes = ["Npgsql.", "MySqlConnector.", "MySql.Data.", "Oracle.ManagedDataAccess.", "Dapper.", "LinqToDB.", "NHibernate.", "RepoDb.", "StackExchange.Redis.", "MongoDB.", "Elastic.", "Elasticsearch.", "Nest.", "Couchbase.", "Cassandra.", "Raven.", "Marten.", "Foundatio."]
        }
    ];
}
