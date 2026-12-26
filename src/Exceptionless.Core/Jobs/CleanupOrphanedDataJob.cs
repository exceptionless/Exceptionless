using System.Linq.Expressions;
using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Aggregations;
using Elastic.Clients.Elasticsearch.Core.Get;
using Elastic.Clients.Elasticsearch.Core.ReindexRethrottle;
using Elastic.Clients.Elasticsearch.QueryDsl;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Repositories.Configuration;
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
    private readonly IEventRepository _eventRepository;
    private readonly ICacheClient _cacheClient;
    private readonly ILockProvider _lockProvider;
    private DateTime? _lastRun;

    public CleanupOrphanedDataJob(ExceptionlessElasticConfiguration config, IStackRepository stackRepository,
        IEventRepository eventRepository, ICacheClient cacheClient, ILockProvider lockProvider,
        TimeProvider timeProvider,
        IResiliencePolicyProvider resiliencePolicyProvider,
        ILoggerFactory loggerFactory
    ) : base(timeProvider, resiliencePolicyProvider, loggerFactory)
    {
        _config = config;
        _elasticClient = config.Client;
        _stackRepository = stackRepository;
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

    public Task DeleteOrphanedEventsByStackAsync(JobContext context) => DeleteOrphanedEventsAsync<Stack>(context, _config.Stacks, e => e.StackId);

    public Task DeleteOrphanedEventsByProjectAsync(JobContext context) => DeleteOrphanedEventsAsync<Project>(context, _config.Projects, e => e.ProjectId);

    public Task DeleteOrphanedEventsByOrganizationAsync(JobContext context) => DeleteOrphanedEventsAsync<Organization>(context, _config.Organizations, e => e.OrganizationId);

    private async Task DeleteOrphanedEventsAsync<T>(JobContext context, IIndex index, Expression<Func<PersistentEvent, object?>> parentId) where T : class, ISupportSoftDeletes
    {
        string parentType = typeof(T).Name;

        // get approximate number of unique parent ids
        var parentCardinality = await SearchAsync<PersistentEvent>(s => s
            .Indices(GetEventIndexPattern())
            .Size(0)
            .AddAggregation("cardinality_parent_id", a => a.Cardinality(c => c.Field(parentId).PrecisionThreshold(40000))), $"counting {parentType} IDs");

        double? uniqueParentIdCount = parentCardinality.Aggregations?.GetCardinality("cardinality_parent_id")?.Value;
        if (!uniqueParentIdCount.HasValue || uniqueParentIdCount.Value <= 0)
            return;

        // break into batches of 500
        const int batchSize = 500;
        int buckets = Math.Max(1, (int)uniqueParentIdCount.Value / batchSize);
        int totalMissingParents = 0;
        int totalParents = 0;

        for (int batchNumber = 0; batchNumber < buckets; batchNumber++)
        {
            await RenewLockAsync(context);

            var parentIdTerms = await SearchAsync<PersistentEvent>(s => s
                .Indices(GetEventIndexPattern())
                .Size(0)
                .AddAggregation("terms_parent_id", a => a.Terms(c => c.Field(parentId).Include(new TermsInclude(batchNumber, buckets)).Size(batchSize * 2))), $"listing {parentType} IDs");

            string[] parentIds = parentIdTerms.Aggregations?.GetStringTerms("terms_parent_id")?.Buckets.Select(b => b.Key.ToString()!).ToArray() ?? [];
            if (parentIds.Length == 0)
                continue;

            totalParents += parentIds.Length;

            string[] missingParentIds = await GetMissingIdsAsync<T>(index, parentIds);
            if (missingParentIds.Length == 0)
            {
                _logger.LogInformation("{BatchNumber}/{BatchCount}: Did not find any missing {ParentType} out of {ParentCount}", batchNumber, buckets, parentType, parentIds.Length);
                continue;
            }

            totalMissingParents += missingParentIds.Length;
            _logger.LogInformation("{BatchNumber}/{BatchCount}: Found {MissingParentCount} missing {ParentType} {MissingParentIds} out of {ParentCount}, deleting their events", batchNumber, buckets, missingParentIds.Length, parentType, missingParentIds, parentIds.Length);
            await DeleteEventsAsync(Infer.Field(parentId), missingParentIds, $"deleting events without {parentType}");
        }

        _logger.LogInformation("Found {MissingParentCount} missing {ParentType} out of {ParentCount}", totalMissingParents, parentType, totalParents);
    }

    private async Task<SearchResponse<T>> SearchAsync<T>(Action<SearchRequestDescriptor<T>> search, string operation) where T : class
    {
        var response = await _elasticClient.SearchAsync(search);
        _logger.LogRequest(response);
        EventRepository.EnsureComplete(response.Shards, response.TimedOut, operation);
        if (!response.IsValidResponse)
            throw new DocumentException($"Elasticsearch could not complete {operation}.", response.ApiCallDetails?.OriginalException);

        return response;
    }

    // Only an explicit answer may mark a parent as missing, because its events are then deleted.
    private async Task<string[]> GetMissingIdsAsync<T>(IIndex index, string[] ids) where T : class, ISupportSoftDeletes
    {
        // An empty ID names no parent and Elasticsearch rejects a multi-get without documents. Those events are kept.
        ids = ids.Where(id => !String.IsNullOrEmpty(id)).ToArray();
        if (ids.Length == 0)
            return [];

        var parents = await ReadDocumentsAsync<T>(index.Name, ids);
        var missingIds = parents.Where(p => !p.Found || p.Source!.IsDeleted).Select(p => p.Id).ToHashSet();
        string[] notFoundIds = parents.Where(p => !p.Found).Select(p => p.Id).ToArray();
        if (notFoundIds.Length == 0)
            return [.. missingIds];

        // A reindex moves the alias before it copies the documents written since it started. Until that copy succeeds, only the previous index has them.
        var versions = await _elasticClient.Indices.ResolveIndexAsync($"{index.Name}-v*", r => r.ExpandWildcards(ExpandWildcard.Open, ExpandWildcard.Closed));
        _logger.LogRequest(versions);
        if (!versions.IsValidResponse)
            throw new DocumentException($"Elasticsearch could not list the versions of {index.Name}.", versions.ApiCallDetails?.OriginalException);

        foreach (var version in versions.Indices)
        {
            // This index holds a record of each document a reindex could not copy, under the ID of that document. The document itself is still in the previous index.
            if (version.Name.EndsWith("-error", StringComparison.Ordinal))
                continue;

            string[] keptIds = (await ReadDocumentsAsync<T>(version.Name, notFoundIds)).Where(p => p.Found && !p.Source!.IsDeleted).Select(p => p.Id).ToArray();
            if (keptIds.Length == 0)
                continue;

            missingIds.ExceptWith(keptIds);
            _logger.LogWarning("Keeping the events of {ParentType} {ParentIds}: found in {VersionedIndexName} but not in {IndexName}", typeof(T).Name, keptIds, version.Name, index.Name);
        }

        return [.. missingIds];
    }

    // A multi-get reports an unreadable document as an item error inside a successful response, and the repository skips it.
    private async Task<GetResult<T>[]> ReadDocumentsAsync<T>(string indexName, string[] ids) where T : class, ISupportSoftDeletes
    {
        var response = await _elasticClient.MultiGetAsync<T>(r => r
            .Index(indexName)
            .Ids(ids)
            .SourceIncludes(Infer.Field<T>(d => d.IsDeleted)));
        _logger.LogRequest(response);

        if (!response.IsValidResponse)
            throw new DocumentException($"Elasticsearch could not read {typeof(T).Name} documents from {indexName}.", response.ApiCallDetails?.OriginalException);

        var error = response.Docs.Select(d => d.Value2).FirstOrDefault(e => e is not null);
        if (error is not null)
            throw new DocumentException($"Elasticsearch could not read {typeof(T).Name} {error.Id} from {indexName}: {error.Error.Reason}");

        return response.Docs.Select(d => d.Value1!).ToArray();
    }

    private async Task DeleteEventsAsync(Field field, string[] ids, string operation)
    {
        var response = await _elasticClient.DeleteByQueryAsync<PersistentEvent>(r => r
            .Indices(GetEventIndexPattern())
            .Conflicts(Conflicts.Proceed)
            // The next phase must not find events this one deleted, which would be reported as version conflicts.
            .Refresh(true)
            .Query(q => q.Terms(t => t.Field(field).Terms(ToTerms(ids)))));
        _logger.LogRequest(response);
        if (response.Failures is { Count: > 0 } failures)
            throw new DocumentException($"Elasticsearch reported {failures.Count} failures while {operation} (first error: {failures.First().Cause.Type}).");

        if (!response.IsValidResponse)
            throw new DocumentException($"Elasticsearch could not complete {operation}.", response.ApiCallDetails?.OriginalException);

        if (response.VersionConflicts > 0)
            _logger.LogWarning("Skipped {VersionConflictCount} events with version conflicts while {Operation}; a later run will retry them", response.VersionConflicts, operation);
    }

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

    private static TermsQueryField ToTerms(string[] ids) => new(ids.Select(FieldValueHelper.ToFieldValue).ToList());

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
