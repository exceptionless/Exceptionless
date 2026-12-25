using System.Linq.Expressions;
using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Aggregations;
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
        int failedBatches = await DeleteOrphanedEventsAsync(context, _config.Stacks, e => e.StackId);
        failedBatches += await DeleteOrphanedEventsAsync(context, _config.Projects, e => e.ProjectId);
        failedBatches += await DeleteOrphanedEventsAsync(context, _config.Organizations, e => e.OrganizationId);

        // Merging duplicates deletes stacks, so leave that until Elasticsearch answers every request completely.
        if (failedBatches > 0)
            return JobResult.FailedWithMessage($"{failedBatches} orphaned event batches failed");

        await FixDuplicateStacks(context);

        return JobResult.Success;
    }

    /// <summary>
    /// Deletes events whose parent is missing or soft deleted. A failed batch is logged and the rest still run, because every run uses the
    /// same order and would otherwise never get past it.
    /// </summary>
    /// <returns>The number of failed batches.</returns>
    private async Task<int> DeleteOrphanedEventsAsync<TParent>(JobContext context, IIndex<TParent> parentIndex, Expression<Func<PersistentEvent, object?>> parentIdField)
        where TParent : class, ISupportSoftDeletes
    {
        string parentType = typeof(TParent).Name;

        // get approximate number of unique parent ids
        var cardinality = await _elasticClient.SearchAsync<PersistentEvent>(s => s
            .Indices(GetEventIndexPattern())
            .Size(0)
            .AddAggregation("cardinality_parent_id", a => a.Cardinality(c => c.Field(parentIdField).PrecisionThreshold(40000))));
        _logger.LogRequest(cardinality);
        EnsureCompleteSearch(cardinality, $"counting {parentType} IDs");

        double? uniqueParentIdCount = cardinality.Aggregations?.GetCardinality("cardinality_parent_id")?.Value;
        if (!uniqueParentIdCount.HasValue || uniqueParentIdCount.Value <= 0)
            return 0;

        // break into batches of 500
        const int batchSize = 500;
        int buckets = (int)uniqueParentIdCount.Value / batchSize;
        buckets = Math.Max(1, buckets);
        int totalMissingParentCount = 0;
        int totalParentIds = 0;
        long totalDeletedEvents = 0;
        long totalConflicts = 0;
        int failedBatches = 0;

        for (int batchNumber = 0; batchNumber < buckets; batchNumber++)
        {
            await RenewLockAsync(context);

            try
            {
                var parentIdTerms = await _elasticClient.SearchAsync<PersistentEvent>(s => s
                    .Indices(GetEventIndexPattern())
                    .Size(0)
                    .AddAggregation("terms_parent_id", a => a.Terms(c => c.Field(parentIdField).Include(new TermsInclude(batchNumber, buckets)).Size(batchSize * 2))));
                _logger.LogRequest(parentIdTerms);
                EnsureCompleteSearch(parentIdTerms, $"listing {parentType} IDs");

                string[] parentIds = parentIdTerms.Aggregations?.GetStringTerms("terms_parent_id")?.Buckets.Select(b => b.Key.ToString()!).ToArray() ?? [];
                if (parentIds.Length == 0)
                    continue;

                totalParentIds += parentIds.Length;

                string[] missingParentIds = await GetMissingParentIdsAsync(parentIndex, parentIds);
                if (missingParentIds.Length == 0)
                {
                    _logger.LogInformation("{BatchNumber}/{BatchCount}: Did not find any missing {ParentType} IDs out of {ParentIdCount}", batchNumber, buckets, parentType, parentIds.Length);
                    continue;
                }

                totalMissingParentCount += missingParentIds.Length;
                _logger.LogInformation("{BatchNumber}/{BatchCount}: Found {MissingParentCount} missing {ParentType} IDs {MissingParentIds} out of {ParentIdCount}", batchNumber, buckets, missingParentIds.Length, parentType, missingParentIds, parentIds.Length);
                var deleteResponse = await _elasticClient.DeleteByQueryAsync<PersistentEvent>(r => r
                    .Indices(GetEventIndexPattern())
                    .Conflicts(Conflicts.Proceed)
                    .Query(q => q.Terms(t => t.Field(parentIdField).Terms(new TermsQueryField(missingParentIds.Select(FieldValueHelper.ToFieldValue).ToList())))));
                _logger.LogRequest(deleteResponse);
                EnsureCompleteDelete(deleteResponse, $"deleting events by {parentType} ID");

                totalDeletedEvents += deleteResponse.Deleted ?? 0;
                totalConflicts += deleteResponse.VersionConflicts ?? 0;
            }
            catch (Exception ex) when (!context.CancellationToken.IsCancellationRequested)
            {
                failedBatches++;
                _logger.LogError(ex, "{BatchNumber}/{BatchCount}: Error deleting orphaned events by {ParentType} ID: {Message}", batchNumber, buckets, parentType, ex.Message);
            }
        }

        _logger.LogInformation("Deleted {DeletedEventCount} orphaned events for {MissingParentCount} missing {ParentType} IDs out of {ParentIdCount}, skipped {ConflictCount} that changed during cleanup, {FailedBatchCount} batches failed", totalDeletedEvents, totalMissingParentCount, parentType, totalParentIds, totalConflicts, failedBatches);
        return failedBatches;
    }

    /// <summary>
    /// Gets the IDs that Elasticsearch reports as not found or soft deleted. Do not use a repository here: a multi-get returns 200 with an
    /// error for each document it could not read, and GetByIdsAsync omits those, so the events of an existing parent would be deleted.
    /// </summary>
    private async Task<string[]> GetMissingParentIdsAsync<TParent>(IIndex<TParent> parentIndex, string[] parentIds) where TParent : class, ISupportSoftDeletes
    {
        var response = await _elasticClient.MultiGetAsync<TParent>(r => r.Index(parentIndex.Name).Ids(parentIds).SourceIncludes(p => p.IsDeleted));
        _logger.LogRequest(response);
        if (!response.IsValidResponse)
            throw new DocumentException($"Elasticsearch could not complete reading {typeof(TParent).Name} IDs.", response.ApiCallDetails?.OriginalException);

        return response.Docs
            .Select(doc => doc.Match(
                parent => parent is { Found: false } or { Source.IsDeleted: true } ? parent.Id : null,
                error => throw new DocumentException($"Elasticsearch could not read {typeof(TParent).Name} {error?.Id} (error: {error?.Error?.Type}).")))
            .OfType<string>()
            .ToArray();
    }

    internal static void EnsureCompleteSearch<T>(SearchResponse<T> response, string operation)
    {
        EventRepository.EnsureComplete(response.Shards, response.TimedOut, operation);
        if (!response.IsValidResponse)
            throw new DocumentException($"Elasticsearch could not complete {operation}.", response.ApiCallDetails?.OriginalException);
    }

    internal static void EnsureCompleteDelete(DeleteByQueryResponse response, string operation)
    {
        if (response.TimedOut is true)
            throw new DocumentException($"Elasticsearch timed out while {operation}.");

        if (response.Failures is { Count: > 0 } failures)
            throw new DocumentException($"Elasticsearch reported {failures.Count} failures while {operation} (first error: {failures.First().Cause.Type}).");

        if (!response.IsValidResponse)
            throw new DocumentException($"Elasticsearch could not complete {operation}.", response.ApiCallDetails?.OriginalException);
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
        EnsureCompleteSearch(duplicateStackAgg, "finding duplicate stacks");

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
            EnsureCompleteSearch(duplicateStackAgg, "finding duplicate stacks");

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
