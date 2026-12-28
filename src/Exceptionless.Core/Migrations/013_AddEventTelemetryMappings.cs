using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories.Configuration;
using Foundatio.Repositories.Elasticsearch.Extensions;
using Foundatio.Repositories.Migrations;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Migrations;

/// <summary>
/// Adds native telemetry mappings to retained event partitions without reindexing. Safe to run again, for example when an older
/// instance created a daily index after this migration completed during a rolling deployment.
/// </summary>
public sealed class AddEventTelemetryMappings : MigrationBase, IRerunnableMigration
{
    private readonly ExceptionlessElasticConfiguration _configuration;

    public AddEventTelemetryMappings(ExceptionlessElasticConfiguration configuration, ILoggerFactory loggerFactory) : base(loggerFactory)
    {
        _configuration = configuration;
        MigrationType = MigrationType.VersionedAndResumable;
        Version = 13;
    }

    public override async Task RunAsync(MigrationContext context)
    {
        var response = await _configuration.Client.Indices.PutMappingAsync<PersistentEvent>(d => d
            .Indices($"{_configuration.Events.Name}-v*-*")
            .AllowNoIndices(true)
            .IgnoreUnavailable(true)
            .Properties(p => p.AddTelemetry()), context.CancellationToken);
        _logger.LogRequest(response);
        if (!response.IsValidResponse)
            throw new InvalidOperationException("Unable to add event telemetry mappings: " + response.DebugInformation);
    }
}
