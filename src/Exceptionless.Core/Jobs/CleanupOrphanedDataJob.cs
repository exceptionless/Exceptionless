using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Aggregations;
using Elastic.Clients.Elasticsearch.Core.ReindexRethrottle;
using Elastic.Clients.Elasticsearch.QueryDsl;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Repositories.Configuration;
using Exceptionless.DateTimeExtensions;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Lock;
using Foundatio.Repositories;
using Foundatio.Repositories.Elasticsearch.Configuration;
using Foundatio.Repositories.Elasticsearch.Extensions;
using Foundatio.Repositories.Elasticsearch.Utility;
using Foundatio.Repositories.Exceptions;
using Foundatio.Repositories.Extensions;
using Foundatio.Repositories.Models;
using Foundatio.Resilience;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace Exceptionless.Core.Jobs;

[Job(Description = "Deletes orphaned data.", IsContinuous = false)]
public class CleanupOrphanedDataJob : JobWithLockBase, IHealthCheck
{
    private readonly ExceptionlessElasticConfiguration _config;
    private readonly ElasticsearchClient _elasticClient;
    private readonly IStackRepository _stackRepository;
    private readonly IProjectRepository _projectRepository;
    private readonly IOrganizationRepository _organizationRepository;
    private readonly IEventRepository _eventRepository;
    private readonly ICacheClient _cacheClient;
    private readonly ILockProvider _lockProvider;
    private DateTime? _lastRun;

    public CleanupOrphanedDataJob(ExceptionlessElasticConfiguration config, IStackRepository stackRepository,
        IProjectRepository projectRepository, IOrganizationRepository organizationRepository,
        IEventRepository eventRepository, ICacheClient cacheClient, ILockProvider lockProvider,
        TimeProvider timeProvider,
        IResiliencePolicyProvider resiliencePolicyProvider,
        ILoggerFactory loggerFactory
    ) : base(timeProvider, resiliencePolicyProvider, loggerFactory)
    {
        _config = config;
        _elasticClient = config.Client;
        _stackRepository = stackRepository;
        _projectRepository = projectRepository;
        _organizationRepository = organizationRepository;
        _eventRepository = eventRepository;
        _cacheClient = cacheClient;
        _lockProvider = lockProvider;
    }

    protected override Task<ILock?> GetLockAsync(CancellationToken cancellationToken = default)
    {
        return _lockProvider.TryAcquireAsync(nameof(CleanupOrphanedDataJob), TimeSpan.FromHours(2), cancellationToken);
    }

    protected override async Task<JobResult> RunInternalAsync(JobContext context)
    {
        await DeleteOrphanedEventsByStackAsync(context);
        await DeleteOrphanedEventsByProjectAsync(context);
        await DeleteOrphanedEventsByOrganizationAsync(context);

        await FixDuplicateStacks(context);

        return JobResult.Success;
    }

    public async Task DeleteOrphanedEventsByStackAsync(JobContext context)
    {
        // get approximate number of unique stack ids
        var stackCardinality = await _elasticClient.SearchAsync<PersistentEvent>(s => s
            .Indices(GetEventIndexPattern())
            .Size(0)
            .AddAggregation("cardinality_stack_id", a => a.Cardinality(c => c.Field(f => f.StackId).PrecisionThreshold(40000))));
        _logger.LogRequest(stackCardinality);

        double? uniqueStackIdCount = stackCardinality.Aggregations?.GetCardinality("cardinality_stack_id")?.Value;
        if (!uniqueStackIdCount.HasValue || uniqueStackIdCount.Value <= 0)
            return;

        // break into batches of 500
        const int batchSize = 500;
        int buckets = (int)uniqueStackIdCount.Value / batchSize;
        buckets = Math.Max(1, buckets);
        int totalOrphanedEventCount = 0;
        int totalStackIds = 0;

        for (int batchNumber = 0; batchNumber < buckets; batchNumber++)
        {
            await RenewLockAsync(context);

            var stackIdTerms = await _elasticClient.SearchAsync<PersistentEvent>(s => s
                .Indices(GetEventIndexPattern())
                .Size(0)
                .AddAggregation("terms_stack_id", a => a.Terms(c => c.Field(f => f.StackId).Include(new TermsInclude(batchNumber, buckets)).Size(batchSize * 2))));
            _logger.LogRequest(stackIdTerms);

            string[] stackIds = stackIdTerms.Aggregations?.GetStringTerms("terms_stack_id")?.Buckets.Select(b => b.Key.ToString()!).ToArray() ?? [];
            if (stackIds.Length == 0)
                continue;

            totalStackIds += stackIds.Length;

            var stacks = await _stackRepository.GetByIdsAsync(stackIds, o => o.ImmediateConsistency());
            var foundStackIds = stacks.Select(stack => stack.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string[] missingStackIds = await GetMissingIdsAsync<Stack>(_config.Stacks, stackIds.Where(stackId => !foundStackIds.Contains(stackId)).ToArray());

            if (missingStackIds.Length == 0)
            {
                _logger.LogInformation("{BatchNumber}/{BatchCount}: Did not find any missing stacks out of {StackIdCount}", batchNumber, buckets, stackIds.Length);
                continue;
            }

            totalOrphanedEventCount += missingStackIds.Length;
            _logger.LogInformation("{BatchNumber}/{BatchCount}: Found {OrphanedEventCount} orphaned events from missing stacks {MissingStackIds} out of {StackIdCount}", batchNumber, buckets, missingStackIds.Length, missingStackIds, stackIds.Length);
            var deleteResponse = await _elasticClient.DeleteByQueryAsync<PersistentEvent>(r => r
                .Indices(GetEventIndexPattern())
                .Query(q => q.Terms(t => t.Field(f => f.StackId).Terms(new TermsQueryField(missingStackIds.Select(FieldValueHelper.ToFieldValue).ToList())))));
            _logger.LogRequest(deleteResponse);
        }

        _logger.LogInformation("Found {OrphanedEventCount} orphaned events from missing stacks out of {StackIdCount}", totalOrphanedEventCount, totalStackIds);
    }

    public async Task DeleteOrphanedEventsByProjectAsync(JobContext context)
    {
        // get approximate number of unique project ids
        var projectCardinality = await _elasticClient.SearchAsync<PersistentEvent>(s => s
            .Indices(GetEventIndexPattern())
            .Size(0)
            .AddAggregation("cardinality_project_id", a => a.Cardinality(c => c.Field(f => f.ProjectId).PrecisionThreshold(40000))));
        _logger.LogRequest(projectCardinality);

        double? uniqueProjectIdCount = projectCardinality.Aggregations?.GetCardinality("cardinality_project_id")?.Value;
        if (!uniqueProjectIdCount.HasValue || uniqueProjectIdCount.Value <= 0)
            return;

        // break into batches of 500
        const int batchSize = 500;
        int buckets = (int)uniqueProjectIdCount.Value / batchSize;
        buckets = Math.Max(1, buckets);
        int totalOrphanedEventCount = 0;
        int totalProjectIds = 0;

        for (int batchNumber = 0; batchNumber < buckets; batchNumber++)
        {
            await RenewLockAsync(context);

            var projectIdTerms = await _elasticClient.SearchAsync<PersistentEvent>(s => s
                .Indices(GetEventIndexPattern())
                .Size(0)
                .AddAggregation("terms_project_id", a => a.Terms(c => c.Field(f => f.ProjectId).Include(new TermsInclude(batchNumber, buckets)).Size(batchSize * 2))));
            _logger.LogRequest(projectIdTerms);

            string[] projectIds = projectIdTerms.Aggregations?.GetStringTerms("terms_project_id")?.Buckets.Select(b => b.Key.ToString()!).ToArray() ?? [];
            if (projectIds.Length == 0)
                continue;

            totalProjectIds += projectIds.Length;

            var projects = await _projectRepository.GetByIdsAsync(projectIds, o => o.ImmediateConsistency());
            var foundProjectIds = projects.Select(project => project.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string[] missingProjectIds = await GetMissingIdsAsync<Project>(_config.Projects, projectIds.Where(projectId => !foundProjectIds.Contains(projectId)).ToArray());

            if (missingProjectIds.Length == 0)
            {
                _logger.LogInformation("{BatchNumber}/{BatchCount}: Did not find any missing projects out of {ProjectIdCount}", batchNumber, buckets, projectIds.Length);
                continue;
            }

            totalOrphanedEventCount += missingProjectIds.Length;
            _logger.LogInformation("{BatchNumber}/{BatchCount}: Found {OrphanedEventCount} orphaned events from missing projects {MissingProjectIds} out of {ProjectIdCount}", batchNumber, buckets, missingProjectIds.Length, missingProjectIds, projectIds.Length);
            var deleteResponse = await _elasticClient.DeleteByQueryAsync<PersistentEvent>(r => r
                .Indices(GetEventIndexPattern())
                .Query(q => q.Terms(t => t.Field(f => f.ProjectId).Terms(new TermsQueryField(missingProjectIds.Select(FieldValueHelper.ToFieldValue).ToList())))));
            _logger.LogRequest(deleteResponse);
        }

        _logger.LogInformation("Found {OrphanedEventCount} orphaned events from missing projects out of {ProjectIdCount}", totalOrphanedEventCount, totalProjectIds);
    }

    public async Task DeleteOrphanedEventsByOrganizationAsync(JobContext context)
    {
        // get approximate number of unique organization ids
        var organizationCardinality = await _elasticClient.SearchAsync<PersistentEvent>(s => s
            .Indices(GetEventIndexPattern())
            .Size(0)
            .AddAggregation("cardinality_organization_id", a => a.Cardinality(c => c.Field(f => f.OrganizationId).PrecisionThreshold(40000))));
        _logger.LogRequest(organizationCardinality);

        double? uniqueOrganizationIdCount = organizationCardinality.Aggregations?.GetCardinality("cardinality_organization_id")?.Value;
        if (!uniqueOrganizationIdCount.HasValue || uniqueOrganizationIdCount.Value <= 0)
            return;

        // break into batches of 500
        const int batchSize = 500;
        int buckets = (int)uniqueOrganizationIdCount.Value / batchSize;
        buckets = Math.Max(1, buckets);
        int totalOrphanedEventCount = 0;
        int totalOrganizationIds = 0;

        for (int batchNumber = 0; batchNumber < buckets; batchNumber++)
        {
            await RenewLockAsync(context);

            var organizationIdTerms = await _elasticClient.SearchAsync<PersistentEvent>(s => s
                .Indices(GetEventIndexPattern())
                .Size(0)
                .AddAggregation("terms_organization_id", a => a.Terms(c => c.Field(f => f.OrganizationId).Include(new TermsInclude(batchNumber, buckets)).Size(batchSize * 2))));
            _logger.LogRequest(organizationIdTerms);

            string[] organizationIds = organizationIdTerms.Aggregations?.GetStringTerms("terms_organization_id")?.Buckets.Select(b => b.Key.ToString()!).ToArray() ?? [];
            if (organizationIds.Length == 0)
                continue;

            totalOrganizationIds += organizationIds.Length;

            var organizations = await _organizationRepository.GetByIdsAsync(organizationIds, o => o.ImmediateConsistency());
            var foundOrganizationIds = organizations.Select(organization => organization.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string[] missingOrganizationIds = await GetMissingIdsAsync<Organization>(_config.Organizations, organizationIds.Where(organizationId => !foundOrganizationIds.Contains(organizationId)).ToArray());

            if (missingOrganizationIds.Length == 0)
            {
                _logger.LogInformation("{BatchNumber}/{BatchCount}: Did not find any missing organizations out of {OrganizationIdCount}", batchNumber, buckets, organizationIds.Length);
                continue;
            }

            totalOrphanedEventCount += missingOrganizationIds.Length;
            _logger.LogInformation("{BatchNumber}/{BatchCount}: Found {OrphanedEventCount} orphaned events from missing organizations {MissingOrganizationIds} out of {OrganizationIdCount}", batchNumber, buckets, missingOrganizationIds.Length, missingOrganizationIds, organizationIds.Length);
            var deleteResponse = await _elasticClient.DeleteByQueryAsync<PersistentEvent>(r => r
                .Indices(GetEventIndexPattern())
                .Query(q => q.Terms(t => t.Field(f => f.OrganizationId).Terms(new TermsQueryField(missingOrganizationIds.Select(FieldValueHelper.ToFieldValue).ToList())))));
            _logger.LogRequest(deleteResponse);
        }

        _logger.LogInformation("Found {OrphanedEventCount} orphaned events from missing organizations out of {OrganizationIdCount}", totalOrphanedEventCount, totalOrganizationIds);
    }

    // The repository skips a document it cannot read, and a reindex moves the alias before it copies the latest documents. So an ID that the
    // repository did not return is only missing when a complete search finds no live document in any version of the index. The error index is
    // left out, because it only has a record of each document a reindex could not copy.
    private async Task<string[]> GetMissingIdsAsync<T>(IIndex index, string[] notFoundIds) where T : class, IIdentity, ISupportSoftDeletes
    {
        if (notFoundIds.Length == 0)
            return [];

        string versions = $"{index.Name}-v*,-{index.Name}-v*-error";
        var refreshResponse = await _elasticClient.Indices.RefreshAsync(versions);
        _logger.LogRequest(refreshResponse);

        // Elasticsearch rejects a search for an empty ID, which no document can have.
        string[] searchableIds = notFoundIds.Where(id => !String.IsNullOrEmpty(id)).ToArray();
        var response = await _elasticClient.SearchAsync<T>(s => s
            .Indices(versions)
            .ExpandWildcards(ExpandWildcard.Open, ExpandWildcard.Closed)
            .AllowPartialSearchResults(false)
            .Size(10000)
            .Source(false)
            .Query(q => q.Bool(b => b
                .Filter(f => f.Ids(i => i.Values(searchableIds)))
                .MustNot(m => m.Term(t => t.Field(d => d.IsDeleted).Value(true))))));
        _logger.LogRequest(response);
        if (!response.IsValidResponse)
            throw new DocumentException($"Elasticsearch could not confirm that {notFoundIds.Length} {typeof(T).Name} documents are missing.", response.ApiCallDetails.OriginalException);

        string[] missingIds = notFoundIds.Except(response.Hits.Select(h => h.Id!)).ToArray();
        await EnsureIndexNotRecreatedAsync<T>(index, versions, missingIds);
        return missingIds;
    }

    // In an index that was lost and recreated, every parent looks deleted. A reindexed or restored index still holds documents that are older
    // than the index itself, but a recreated one does not. New documents do not change that, so the job stays stopped.
    private async Task EnsureIndexNotRecreatedAsync<T>(IIndex index, string versions, IReadOnlyCollection<string> missingIds) where T : class, IIdentity
    {
        if (missingIds.Count == 0)
            return;

        var settingsResponse = await _elasticClient.Indices.GetSettingsAsync(r => r.Indices(index.Name));
        _logger.LogRequest(settingsResponse);
        var settings = settingsResponse.Settings?.Values.SingleOrDefault()?.Settings;
        var indexCreatedUtc = (settings?.Index ?? settings)?.CreationDate?.UtcDateTime
            ?? throw new DocumentException($"Elasticsearch did not return when the {typeof(T).Name} index was created.", settingsResponse.ApiCallDetails.OriginalException);

        // A few removed stacks are normal, but each organization and project can hold many events.
        int allowedOlderMissing = typeof(T) == typeof(Stack) ? 10 : 0;
        string indexCreatedId = GetFirstId(indexCreatedUtc);
        string[] olderMissingIds = missingIds.Where(id => !String.IsNullOrEmpty(id) && String.CompareOrdinal(id, indexCreatedId) < 0).ToArray();
        if (olderMissingIds.Length <= allowedOlderMissing)
            return;

        // The clocks of the servers can differ, so a document from the last hour before the index does not prove anything.
        var olderResponse = await _elasticClient.SearchAsync<T>(s => s
            .Indices(versions)
            .AllowPartialSearchResults(false)
            .Size(1)
            .Source(false)
            .Query(q => q.Range(r => r.Term(t => t.Field(d => d.Id).Lt(GetFirstId(indexCreatedUtc.SubtractHours(1)))))));
        _logger.LogRequest(olderResponse);
        if (olderResponse.IsValidResponse && olderResponse.Hits.Count > 0)
            return;

        throw new DocumentException($"Orphan cleanup stopped: {olderMissingIds.Length} {typeof(T).Name} documents that events reference are missing, and no document that is older than the index was found in it. "
            + "It was probably lost and recreated. Restore it from a snapshot. If that is not possible, or the documents were removed on purpose, delete the events that reference them by hand. "
            + $"The first missing IDs are {String.Join(", ", olderMissingIds.Take(10))}.", olderResponse.ApiCallDetails.OriginalException);
    }

    // An ID starts with the second it was created in, so IDs sort by time.
    private static string GetFirstId(DateTime createdUtc) => new DateTimeOffset(createdUtc).ToUnixTimeSeconds().ToString("x8");

    public async Task FixDuplicateStacks(JobContext context)
    {
        _logger.LogInformation("Getting duplicate stacks");

        var duplicateStackAgg = await _elasticClient.SearchAsync<Stack>(q => q
            .Indices(_config.Stacks.VersionedName)
            .Query(q => q.QueryString(qs => qs.Query("is_deleted:false")))
            .Size(0)
            .AddAggregation("stacks", a => a.Terms(t => t.Field(f => f.DuplicateSignature).MinDocCount(2).Size(10000))));
        _logger.LogRequest(duplicateStackAgg, LogLevel.Trace);

        var buckets = duplicateStackAgg.Aggregations?.GetStringTerms("stacks")?.Buckets.ToList() ?? [];
        int total = buckets.Count;
        int processed = 0;
        int error = 0;
        long totalUpdatedEventCount = 0;
        var lastStatus = _timeProvider.GetUtcNow().UtcDateTime;
        int batch = 1;

        while (buckets.Count > 0)
        {
            _logger.LogInformation($"Found {buckets.Count} duplicate stacks in batch #{batch}.");
            await RenewLockAsync(context);

            foreach (var duplicateSignature in buckets)
            {
                string? projectId = null;
                string? signature = null;
                try
                {
                    string[] parts = duplicateSignature.Key.ToString().Split(':');
                    if (parts.Length != 2)
                    {
                        _logger.LogError("Error parsing duplicate signature {DuplicateSignature}", duplicateSignature.Key.ToString());
                        continue;
                    }

                    projectId = parts[0];
                    signature = parts[1];

                    var stacks = await _stackRepository.FindAsync(q => q.Project(projectId).FieldEquals(s => s.SignatureHash, signature));
                    if (stacks.Documents.Count < 2)
                    {
                        _logger.LogError("Did not find multiple stacks with signature {SignatureHash} and project {ProjectId}", signature, projectId);
                        continue;
                    }

                    var eventCounts = await _eventRepository.CountAsync(q => q.Stack(stacks.Documents.Select(s => s.Id)).AggregationsExpression("terms:stack_id"));
                    var eventCountBuckets = eventCounts.Aggregations.Terms("terms_stack_id")?.Buckets ?? new List<Foundatio.Repositories.Models.KeyedBucket<string>>();

                    // we only need to update events if more than one stack has events associated to it
                    bool shouldUpdateEvents = eventCountBuckets.Count > 1;

                    // default to using the oldest stack
                    var targetStack = stacks.Documents.OrderBy(s => s.CreatedUtc).First();
                    var duplicateStacks = stacks.Documents.OrderBy(s => s.CreatedUtc).Skip(1).ToList();

                    // use the stack that has the most events on it so we can reduce the number of updates
                    if (eventCountBuckets.Count > 0)
                    {
                        string targetStackId = eventCountBuckets.OrderByDescending(b => b.Total).First().Key;
                        targetStack = stacks.Documents.Single(d => d.Id == targetStackId);
                        duplicateStacks = stacks.Documents.Where(d => d.Id != targetStackId).ToList();
                    }

                    targetStack.CreatedUtc = stacks.Documents.Min(d => d.CreatedUtc);
                    targetStack.SetStatus(stacks.Documents.FirstOrDefault(d => d.Status is not StackStatus.Open)?.Status ?? StackStatus.Open);
                    targetStack.LastOccurrence = stacks.Documents.Max(d => d.LastOccurrence);
                    targetStack.SnoozeUntilUtc = stacks.Documents.Max(d => d.SnoozeUntilUtc);
                    targetStack.DateFixed = stacks.Documents.Max(d => d.DateFixed);
                    targetStack.TotalOccurrences += duplicateStacks.Sum(d => d.TotalOccurrences);
                    targetStack.Tags.AddRange(duplicateStacks.SelectMany(d => d.Tags));
                    targetStack.References = stacks.Documents.SelectMany(d => d.References).Distinct().ToList();
                    targetStack.OccurrencesAreCritical = stacks.Documents.Any(d => d.OccurrencesAreCritical);

                    duplicateStacks.ForEach(s => s.IsDeleted = true);
                    await _stackRepository.SaveAsync(duplicateStacks);
                    await _stackRepository.SaveAsync(targetStack);
                    processed++;

                    long eventsToMove = eventCountBuckets.Where(b => b.Key != targetStack.Id).Sum(b => b.Total) ?? 0;
                    _logger.LogInformation("De-duped stack: Target={TargetId} Events={EventCount} Dupes={DuplicateIds} HasEvents={HasEvents}", targetStack.Id, eventsToMove, duplicateStacks.Select(s => s.Id), shouldUpdateEvents);

                    if (shouldUpdateEvents)
                    {
                        var response = await _elasticClient.UpdateByQueryAsync<PersistentEvent>(u => u
                            .Indices(GetEventIndexPattern())
                            .Query(q => q.Bool(b => b.Must(m => m
                                .Terms(t => t.Field(f => f.StackId).Terms(new TermsQueryField(duplicateStacks.Select(s => FieldValueHelper.ToFieldValue(s.Id)).ToList())))
                            )))
                            .Script(s => s.Source($"ctx._source.stack_id = '{targetStack.Id}'").Lang(ScriptLanguage.Painless))
                            .Conflicts(Conflicts.Proceed)
                            .WaitForCompletion(false));
                        _logger.LogRequest(response, LogLevel.Trace);

                        var taskStartedTime = _timeProvider.GetUtcNow().UtcDateTime;
                        var taskId = response.Task;
                        int attempts = 0;
                        long affectedRecords = 0;
                        do
                        {
                            attempts++;
                            var taskStatus = await _elasticClient.Tasks.GetAsync(taskId!.FullyQualifiedId);
                            var status = taskStatus.Task.Status as ReindexStatus;
                            if (taskStatus.Completed)
                            {
                                // TODO: need to check to see if the task failed or completed successfully. Throw if it failed.
                                if (_timeProvider.GetUtcNow().UtcDateTime.Subtract(taskStartedTime) > TimeSpan.FromSeconds(30))
                                    _logger.LogInformation("Script operation task ({TaskId}) completed: Created: {Created} Updated: {Updated} Deleted: {Deleted} Conflicts: {Conflicts} Total: {Total}", taskId, status?.Created, status?.Updated, status?.Deleted, status?.VersionConflicts, status?.Total);

                                affectedRecords += (status?.Created ?? 0) + (status?.Updated ?? 0) + (status?.Deleted ?? 0);
                                break;
                            }

                            if (_timeProvider.GetUtcNow().UtcDateTime.Subtract(taskStartedTime) > TimeSpan.FromSeconds(30))
                            {
                                await RenewLockAsync(context);
                                _logger.LogInformation("Checking script operation task ({TaskId}) status: Created: {Created} Updated: {Updated} Deleted: {Deleted} Conflicts: {Conflicts} Total: {Total}", taskId, status?.Created, status?.Updated, status?.Deleted, status?.VersionConflicts, status?.Total);
                            }

                            var delay = TimeSpan.FromMilliseconds(50);
                            if (attempts > 20)
                                delay = TimeSpan.FromSeconds(5);
                            else if (attempts > 10)
                                delay = TimeSpan.FromSeconds(1);
                            else if (attempts > 5)
                                delay = TimeSpan.FromMilliseconds(250);

                            await Task.Delay(delay, _timeProvider, context.CancellationToken);
                        } while (true);

                        _logger.LogInformation("Migrated stack events: Target={TargetId} Events={UpdatedEvents} Dupes={DuplicateIds}", targetStack.Id, affectedRecords, duplicateStacks.Select(s => s.Id));

                        totalUpdatedEventCount += affectedRecords;
                    }

                    if (_timeProvider.GetUtcNow().UtcDateTime.Subtract(lastStatus) > TimeSpan.FromSeconds(5))
                    {
                        lastStatus = _timeProvider.GetUtcNow().UtcDateTime;
                        _logger.LogInformation("Total={Processed}/{Total} Errors={ErrorCount}", processed, total, error);
                        await _cacheClient.RemoveByPrefixAsync(nameof(Stack));
                    }
                }
                catch (Exception ex)
                {
                    error++;
                    _logger.LogError(ex, "Error fixing duplicate stack {ProjectId} {SignatureHash}", projectId, signature);
                }
            }

            await _elasticClient.Indices.RefreshAsync(_config.Stacks.VersionedName);
            duplicateStackAgg = await _elasticClient.SearchAsync<Stack>(q => q
                .Indices(_config.Stacks.VersionedName)
                .Query(q => q.QueryString(qs => qs.Query("is_deleted:false")))
                .Size(0)
                .AddAggregation("stacks", a => a.Terms(t => t.Field(f => f.DuplicateSignature).MinDocCount(2).Size(10000))));
            _logger.LogRequest(duplicateStackAgg, LogLevel.Trace);

            buckets = duplicateStackAgg.Aggregations?.GetStringTerms("stacks")?.Buckets.ToList() ?? [];
            total += buckets.Count;
            batch++;

            _logger.LogInformation("Done de-duping stacks: Total={Processed}/{Total} Errors={ErrorCount}", processed, total, error);
            await _cacheClient.RemoveByPrefixAsync(nameof(Stack));
        }
    }

    private Task RenewLockAsync(JobContext context)
    {
        _lastRun = _timeProvider.GetUtcNow().UtcDateTime;
        return context.RenewLockAsync();
    }

    private string GetEventIndexPattern()
    {
        return $"{_config.Events.VersionedName}-*";
    }

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!_lastRun.HasValue)
            return Task.FromResult(HealthCheckResult.Healthy("Job has not been run yet."));

        if (_timeProvider.GetUtcNow().UtcDateTime.Subtract(_lastRun.Value) > TimeSpan.FromMinutes(65))
            return Task.FromResult(HealthCheckResult.Unhealthy("Job has not run in the last 65 minutes."));

        return Task.FromResult(HealthCheckResult.Healthy("Job has run in the last 65 minutes."));
    }
}
