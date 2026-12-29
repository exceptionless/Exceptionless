using System.Linq.Expressions;
using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Aggregations;
using Elastic.Clients.Elasticsearch.Core.Get;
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
using Foundatio.Repositories.Utility;
using Foundatio.Resilience;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace Exceptionless.Core.Jobs;

[Job(Description = "Deletes orphaned data.", IsContinuous = false)]
public class CleanupOrphanedDataJob : JobWithLockBase, IHealthCheck
{
    // Up to this many parents of a type may be missing whatever their share, because on a small install one removed organization can be half of them.
    private const int AlwaysAllowedMissingParents = 10;

    private readonly ExceptionlessElasticConfiguration _config;
    private readonly ElasticsearchClient _elasticClient;
    private readonly IOrganizationRepository _organizationRepository;
    private readonly IProjectRepository _projectRepository;
    private readonly IStackRepository _stackRepository;
    private readonly IEventRepository _eventRepository;
    private readonly ICacheClient _cacheClient;
    private readonly ILockProvider _lockProvider;
    private DateTime? _lastRun;

    public CleanupOrphanedDataJob(ExceptionlessElasticConfiguration config, IOrganizationRepository organizationRepository,
        IProjectRepository projectRepository, IStackRepository stackRepository,
        IEventRepository eventRepository, ICacheClient cacheClient, ILockProvider lockProvider,
        TimeProvider timeProvider,
        IResiliencePolicyProvider resiliencePolicyProvider,
        ILoggerFactory loggerFactory
    ) : base(timeProvider, resiliencePolicyProvider, loggerFactory)
    {
        _config = config;
        _elasticClient = config.Client;
        _organizationRepository = organizationRepository;
        _projectRepository = projectRepository;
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
        await DeleteOrphanedEventsAsync(context);
        await FixDuplicateStacks(context);

        return JobResult.Success;
    }

    public async Task DeleteOrphanedEventsAsync(JobContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Every parent type is checked before anything is deleted, so that a run that stops has deleted nothing.
        // The stacks and projects of a removed organization are gone too. They must not count as missing again, or removing one large organization would stop the job.
        string[] organizationIds = await FindMissingParentsAsync<Organization>(context, _organizationRepository, _config.Organizations, e => e.OrganizationId, []);
        var inMissingOrganization = ToTermsQueries(e => e.OrganizationId, organizationIds);
        string[] projectIds = await FindMissingParentsAsync<Project>(context, _projectRepository, _config.Projects, e => e.ProjectId, inMissingOrganization);
        var inMissingProject = ToTermsQueries(e => e.ProjectId, projectIds);
        string[] stackIds = await FindMissingParentsAsync<Stack>(context, _stackRepository, _config.Stacks, e => e.StackId, [.. inMissingOrganization, .. inMissingProject]);

        await DeleteEventsAsync<Stack>(context, e => e.StackId, stackIds, RestoreUnfinishedMergesAsync);
        await DeleteEventsAsync<Project>(context, e => e.ProjectId, projectIds);
        await DeleteEventsAsync<Organization>(context, e => e.OrganizationId, organizationIds);
    }

    /// <summary>Returns the IDs of the missing parents of all events that match none of the <paramref name="excluded"/> queries.</summary>
    /// <exception cref="DocumentException">So many parents are missing that their index was probably lost.</exception>
    private async Task<string[]> FindMissingParentsAsync<T>(JobContext context, ISearchableReadOnlyRepository<T> repository, IIndex index, Expression<Func<PersistentEvent, object?>> parentId, Query[] excluded) where T : class, ISupportSoftDeletes, new()
    {
        string parentType = typeof(T).Name;
        var query = new BoolQuery { MustNot = excluded };

        // get approximate number of unique parent ids
        var parentCardinality = await SearchAsync<PersistentEvent>(s => s
            .Indices(GetEventIndexPattern())
            .Query(query)
            .Size(0)
            .AddAggregation("cardinality_parent_id", a => a.Cardinality(c => c.Field(parentId).PrecisionThreshold(40000))), $"counting {parentType} IDs");

        double? uniqueParentIdCount = parentCardinality.Aggregations?.GetCardinality("cardinality_parent_id")?.Value;
        if (!uniqueParentIdCount.HasValue || uniqueParentIdCount.Value <= 0)
            return [];

        // break into batches of 500
        const int batchSize = 500;
        int buckets = Math.Max(1, (int)uniqueParentIdCount.Value / batchSize);
        var missingParentIds = new List<string>();
        var allNotFoundIds = new List<string>();
        int totalParents = 0;
        int olderNotFound = 0;
        int olderFound = 0;
        var indexCreatedUtc = await GetCreatedUtcAsync(index);

        for (int batchNumber = 0; batchNumber < buckets; batchNumber++)
        {
            await RenewLockAsync(context);

            var parentIdTerms = await SearchAsync<PersistentEvent>(s => s
                .Indices(GetEventIndexPattern())
                .Query(query)
                .Size(0)
                .AddAggregation("terms_parent_id", a => a.Terms(c => c.Field(parentId).Include(new TermsInclude(batchNumber, buckets)).Size(batchSize * 2))), $"listing {parentType} IDs");

            // An empty ID names no parent and Elasticsearch rejects a multi-get without documents. Those events are kept.
            string[] parentIds = parentIdTerms.Aggregations?.GetStringTerms("terms_parent_id")?.Buckets.Select(b => b.Key.ToString()!).Where(id => !String.IsNullOrEmpty(id)).ToArray() ?? [];
            if (parentIds.Length is 0)
                continue;

            totalParents += parentIds.Length;

            var (softDeletedIds, notFoundIds) = await GetMissingIdsAsync<T>(index, parentIds);
            allNotFoundIds.AddRange(notFoundIds);
            // The clocks of the servers can differ. A parent from the hour before the index can be lost, but does not prove that the index is intact.
            olderNotFound += notFoundIds.Count(id => IsCreatedBefore(id, indexCreatedUtc));
            olderFound += parentIds.Except(notFoundIds).Count(id => IsCreatedBefore(id, indexCreatedUtc.AddHours(-1)));
            missingParentIds.AddRange(softDeletedIds);
            missingParentIds.AddRange(notFoundIds);
            _logger.LogInformation("{BatchNumber}/{BatchCount}: Found {MissingParentCount} missing {ParentType} out of {ParentCount}", batchNumber, buckets, softDeletedIds.Length + notFoundIds.Length, parentType, parentIds.Length);
        }

        _logger.LogInformation("Found {MissingParentCount} missing {ParentType} out of {ParentCount}", missingParentIds.Count, parentType, totalParents);
        await EnsureIndexNotLostAsync(repository, allNotFoundIds, totalParents, olderNotFound, olderFound);

        return [.. missingParentIds];
    }

    // A lost index looks the same as removed parents, and would make this job delete all events. Soft deleted parents do not count: their documents prove the index has them.
    private async Task EnsureIndexNotLostAsync<T>(ISearchableReadOnlyRepository<T> repository, IReadOnlyCollection<string> notFoundIds, int total, int olderNotFound, int olderFound) where T : class, new()
    {
        int notFound = notFoundIds.Count;
        if (notFound is 0)
            return;

        string parentType = typeof(T).Name;
        string advice = "No events were deleted. If the index was lost or recreated, restore it from a snapshot. If that is not possible, or these documents were removed on purpose, "
            + $"delete the events that reference them by hand. The first missing IDs are {String.Join(", ", notFoundIds.Take(10))}";

        // A count that misses documents can only stop the job, never let it continue.
        long documents = await repository.CountAsync(o => o.IncludeSoftDeletes());
        if (documents is 0)
            throw new DocumentException($"Orphan cleanup stopped: the {parentType} index holds no documents, but events reference {total}. {advice}.");

        // A reindexed or restored index still holds older parents. New parents do not change this answer, so the job stays stopped until the index is restored.
        // Each organization and project can hold many events, so losing even one of them counts.
        int allowedOlderNotFound = typeof(T) == typeof(Stack) ? AlwaysAllowedMissingParents : 0;
        if (olderNotFound > allowedOlderNotFound && olderFound is 0)
            throw new DocumentException($"Orphan cleanup stopped: {olderNotFound} {parentType} documents that events reference and that are older than the index are missing, and no older one is left. {advice}.");

        if (notFound > AlwaysAllowedMissingParents && notFound > total / 2)
            throw new DocumentException($"Orphan cleanup stopped: {notFound} of the {total} {parentType} documents that events reference are missing, which is more than half. {advice}.");
    }

    private async Task<DateTime> GetCreatedUtcAsync(IIndex index)
    {
        var response = await _elasticClient.Indices.GetSettingsAsync(r => r.Indices(index.Name));
        _logger.LogRequest(response);
        var settings = response.Settings?.Values.SingleOrDefault()?.Settings;
        return (settings?.Index ?? settings)?.CreationDate?.UtcDateTime
            ?? throw new DocumentException($"Elasticsearch did not return when {index.Name} was created.", response.ApiCallDetails?.OriginalException);
    }

    // An ID holds the time it was created.
    private static bool IsCreatedBefore(string id, DateTime cutoffUtc) => ObjectId.TryParse(id, out var objectId) && objectId.CreationTime < cutoffUtc;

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
    private async Task<(string[] SoftDeleted, string[] NotFound)> GetMissingIdsAsync<T>(IIndex index, string[] ids) where T : class, ISupportSoftDeletes
    {
        var parents = await ReadDocumentsAsync<T>(index.Name, ids);
        string[] softDeletedIds = parents.Where(p => p.Found && p.Source!.IsDeleted).Select(p => p.Id).ToArray();
        string[] notFoundIds = parents.Where(p => !p.Found).Select(p => p.Id).ToArray();
        if (notFoundIds.Length is 0)
            return (softDeletedIds, []);

        // A reindex moves the alias before it copies the documents written since it started. Until that copy succeeds, only the previous index has them.
        var versions = await _elasticClient.Indices.ResolveIndexAsync($"{index.Name}-v*", r => r.ExpandWildcards(ExpandWildcard.Open, ExpandWildcard.Closed));
        _logger.LogRequest(versions);
        if (!versions.IsValidResponse)
            throw new DocumentException($"Elasticsearch could not list the versions of {index.Name}.", versions.ApiCallDetails?.OriginalException);

        var missingIds = notFoundIds.ToHashSet();
        foreach (var version in versions.Indices)
        {
            // This index holds a record of each document a reindex could not copy, under the ID of that document. The document itself is still in the previous index.
            if (version.Name.EndsWith("-error", StringComparison.Ordinal))
                continue;

            string[] keptIds = (await ReadDocumentsAsync<T>(version.Name, notFoundIds)).Where(p => p.Found && !p.Source!.IsDeleted).Select(p => p.Id).ToArray();
            if (keptIds.Length is 0)
                continue;

            missingIds.ExceptWith(keptIds);
            _logger.LogWarning("Keeping the events of {ParentType} {ParentIds}: found in {VersionedIndexName} but not in {IndexName}", typeof(T).Name, keptIds, version.Name, index.Name);
        }

        return (softDeletedIds, [.. missingIds]);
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

    // A merge that was interrupted leaves events on a deleted duplicate. It is merged again once it is restored.
    private async Task<string[]> RestoreUnfinishedMergesAsync(string[] stackIds)
    {
        string[] mergedIds = await _stackRepository.GetMergedDuplicateIdsAsync(stackIds);
        if (mergedIds.Length is 0)
            return [];

        await _stackRepository.PatchAsync(mergedIds, new PartialPatch(new { is_deleted = false }), o => o.ImmediateConsistency());
        _logger.LogWarning("Restored duplicate stacks {DuplicateIds}: their merge did not move every event", mergedIds);

        return mergedIds;
    }

    private async Task DeleteEventsAsync<T>(JobContext context, Expression<Func<PersistentEvent, object?>> parentId, string[] missingParentIds, Func<string[], Task<string[]>>? restoreAsync = null)
    {
        foreach (string[] batch in missingParentIds.Chunk(1000))
        {
            await RenewLockAsync(context);
            string[] ids = restoreAsync is null ? batch : batch.Except(await restoreAsync(batch)).ToArray();
            if (ids.Length is 0)
                continue;

            _logger.LogInformation("Deleting the events of {MissingParentCount} missing {ParentType} {MissingParentIds}", ids.Length, typeof(T).Name, ids);
            await DeleteEventsAsync(ToTermsQuery(parentId, ids), $"deleting events without {typeof(T).Name}");
        }
    }

    private async Task DeleteEventsAsync(Query query, string operation)
    {
        var response = await _elasticClient.DeleteByQueryAsync<PersistentEvent>(r => r
            .Indices(GetEventIndexPattern())
            .Conflicts(Conflicts.Proceed)
            // The next phase must not find events this one deleted, which would be reported as version conflicts.
            .Refresh(true)
            // The default of one minute would end the job in the middle of a large delete.
            .RequestConfiguration(c => c.RequestTimeout(TimeSpan.FromHours(1)))
            .Query(query));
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

        var buckets = await GetDuplicateSignaturesAsync();
        int total = buckets.Count;
        int processed = 0;
        int error = 0;
        var lastStatus = _timeProvider.GetUtcNow().UtcDateTime;
        int batch = 1;

        while (buckets.Count > 0)
        {
            _logger.LogInformation($"Found {buckets.Count} duplicate stacks in batch #{batch}.");
            int processedBefore = processed;

            foreach (var duplicateSignature in buckets)
            {
                await RenewLockAsync(context);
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

                    var foundStacks = await _stackRepository.FindAsync(q => q.Project(projectId).FieldEquals(s => s.SignatureHash, signature));
                    if (foundStacks.Documents.Count < 2)
                    {
                        _logger.LogError("Did not find multiple stacks with signature {SignatureHash} and project {ProjectId}", signature, projectId);
                        continue;
                    }

                    // use the stack that has the most events on it so we can reduce the number of updates, or else the oldest stack
                    string[] stackIds = foundStacks.Documents.Select(s => s.Id).ToArray();
                    var eventCounts = await _eventRepository.CountAsync(q => q.Stack(stackIds).AggregationsExpression("terms:stack_id"));
                    string targetStackId = eventCounts.Aggregations.Terms("terms_stack_id")?.Buckets.MaxBy(b => b.Total)?.Key
                        ?? foundStacks.Documents.MinBy(s => s.CreatedUtc)!.Id;
                    string[] duplicateStackIds = stackIds.Where(id => !String.Equals(id, targetStackId, StringComparison.Ordinal)).ToArray();

                    // The next run deletes every event of a deleted stack, so no duplicate is deleted before its events are moved.
                    await MoveEventsAsync(context, duplicateStackIds, targetStackId);

                    // The move can take minutes, in which the stacks change or are deleted. Saving a copy from before it would undo those changes.
                    var stacks = await _stackRepository.GetByIdsAsync(stackIds, o => o.IncludeSoftDeletes());
                    var targetStack = stacks.Single(s => String.Equals(s.Id, targetStackId, StringComparison.Ordinal));
                    var duplicateStacks = stacks.Where(s => duplicateStackIds.Contains(s.Id)).ToList();

                    targetStack.CreatedUtc = stacks.Min(d => d.CreatedUtc);
                    targetStack.SetStatus(stacks.FirstOrDefault(d => d.Status is not StackStatus.Open)?.Status ?? StackStatus.Open);
                    targetStack.LastOccurrence = stacks.Max(d => d.LastOccurrence);
                    targetStack.SnoozeUntilUtc = stacks.Max(d => d.SnoozeUntilUtc);
                    targetStack.DateFixed = stacks.Max(d => d.DateFixed);
                    MergeOccurrences(targetStack, duplicateStacks);
                    targetStack.Tags.AddRange(duplicateStacks.SelectMany(d => d.Tags));
                    targetStack.References = stacks.SelectMany(d => d.References).Distinct().ToList();
                    targetStack.OccurrencesAreCritical = stacks.Any(d => d.OccurrencesAreCritical);

                    // The target now has the events of every stack, so it stays unless all of them were deleted.
                    targetStack.IsDeleted = stacks.All(s => s.IsDeleted);
                    duplicateStacks.ForEach(s => s.IsDeleted = true);

                    // The target is saved first, so that no duplicate is deleted before its data is on the target. Refreshed, because clearing
                    // the stack cache below also clears the list that hides deleted stacks until the next refresh.
                    try
                    {
                        await _stackRepository.SaveAsync(targetStack, o => o.ImmediateConsistency());
                        await _stackRepository.SaveAsync(duplicateStacks, o => o.ImmediateConsistency());
                    }
                    finally
                    {
                        // Events could still arrive on the duplicates until they were deleted. The save can also fail after that, such as when the cache is unavailable.
                        // If this move fails or never runs, the next cleanup finds the duplicates in MergedOccurrences and restores them.
                        await MoveEventsAsync(context, duplicateStackIds, targetStackId);
                    }

                    processed++;
                    _logger.LogInformation("De-duped stack: Target={TargetId} Dupes={DuplicateIds}", targetStackId, duplicateStackIds);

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
                    _logger.LogError(ex, "Error fixing duplicate stack {ProjectId} {SignatureHash}: {Message}", projectId, signature, ex.Message);
                }
            }

            _logger.LogInformation("Done de-duping stacks: Total={Processed}/{Total} Errors={ErrorCount}", processed, total, error);
            var refresh = await _elasticClient.Indices.RefreshAsync(_config.Stacks.VersionedName);
            _logger.LogRequest(refresh);
            await _cacheClient.RemoveByPrefixAsync(nameof(Stack));

            // The remaining duplicates would be found again and fail again. The next run retries them.
            if (processed == processedBefore)
                break;

            buckets = await GetDuplicateSignaturesAsync();
            total += buckets.Count;
            batch++;
        }
    }

    // A duplicate can stay live after its occurrences were added to the target, because the stacks are not saved atomically. The target records
    // what it got from each duplicate in the same document as its total, so a later merge does not add those occurrences again. It also takes
    // over what its duplicates recorded, so that cleanup still finds the live stack for a duplicate that was merged in several steps.
    private static void MergeOccurrences(Stack targetStack, IReadOnlyCollection<Stack> duplicateStacks)
    {
        var occurrences = new Dictionary<string, int>();
        var ownOccurrences = new Dictionary<string, int>();
        foreach (var stack in duplicateStacks.Append(targetStack))
        {
            int remaining = stack.TotalOccurrences;
            foreach (var (id, count) in stack.MergedOccurrences ?? [])
            {
                // The total can be lower than the recorded counts after the stack was reset.
                int merged = Math.Min(count, remaining);
                remaining -= merged;
                occurrences[id] = Math.Max(merged, occurrences.GetValueOrDefault(id));
            }

            ownOccurrences[stack.Id] = remaining;
        }

        foreach (var (id, count) in ownOccurrences)
            occurrences[id] = count;

        targetStack.TotalOccurrences = occurrences.Values.Sum();
        occurrences.Remove(targetStack.Id);
        targetStack.MergedOccurrences = occurrences;
    }

    private async Task<IReadOnlyCollection<StringTermsBucket>> GetDuplicateSignaturesAsync()
    {
        var response = await SearchAsync<Stack>(q => q
            .Indices(_config.Stacks.VersionedName)
            .Query(q => q.QueryString(qs => qs.Query("is_deleted:false")))
            .Size(0)
            .AddAggregation("stacks", a => a.Terms(t => t.Field(f => f.DuplicateSignature).MinDocCount(2).Size(10000))), "listing duplicate stacks");

        return response.Aggregations?.GetStringTerms("stacks")?.Buckets ?? [];
    }

    // Returns once a complete count finds no event on the duplicate stacks. New events can arrive during a move, so it is repeated while fewer are left each time.
    private async Task MoveEventsAsync(JobContext context, string[] duplicateStackIds, string targetStackId)
    {
        long remaining = await CountEventsAsync(duplicateStackIds);
        while (remaining > 0)
        {
            var response = await _elasticClient.UpdateByQueryAsync<PersistentEvent>(u => u
                .Indices(GetEventIndexPattern())
                .Query(q => q.Terms(t => t.Field(f => f.StackId).Terms(ToTerms(duplicateStackIds))))
                // Elasticsearch limits how often it compiles new scripts, so the ID must not be part of the source.
                .Script(s => s.Source("ctx._source.stack_id = params.stackId").Lang(ScriptLanguage.Painless).Params(p => p.Add("stackId", targetStackId)))
                .Conflicts(Conflicts.Proceed)
                .WaitForCompletion(false));
            _logger.LogRequest(response, LogLevel.Trace);
            if (response.Task is null)
                throw new DocumentException($"Elasticsearch could not start moving events to stack {targetStackId}.", response.ApiCallDetails?.OriginalException);

            await WaitForTaskAsync(context, response.Task.FullyQualifiedId);

            long left = await CountEventsAsync(duplicateStackIds);
            _logger.LogInformation("Moved stack events: Target={TargetId} Before={EventCount} After={RemainingEventCount} Dupes={DuplicateIds}", targetStackId, remaining, left, duplicateStackIds);
            if (left >= remaining)
                throw new DocumentException($"{left} events are still on duplicates of stack {targetStackId}.");

            remaining = left;
        }
    }

    private async Task WaitForTaskAsync(JobContext context, string taskId)
    {
        var startedUtc = _timeProvider.GetUtcNow().UtcDateTime;
        for (int attempt = 1; ; attempt++)
        {
            var response = await _elasticClient.Tasks.GetAsync(taskId);
            _logger.LogRequest(response);
            if (!response.IsValidResponse)
                throw new DocumentException($"Elasticsearch could not read task {taskId}.", response.ApiCallDetails?.OriginalException);

            if (response.Completed)
                return;

            if (_timeProvider.GetUtcNow().UtcDateTime.Subtract(startedUtc) > TimeSpan.FromSeconds(30))
            {
                await RenewLockAsync(context);
                _logger.LogInformation("Waiting for task {TaskId} since {StartedUtc}", taskId, startedUtc);
            }

            var delay = attempt switch
            {
                > 20 => TimeSpan.FromSeconds(5),
                > 10 => TimeSpan.FromSeconds(1),
                > 5 => TimeSpan.FromMilliseconds(250),
                _ => TimeSpan.FromMilliseconds(50)
            };
            await Task.Delay(delay, _timeProvider, context.CancellationToken);
        }
    }

    private async Task<long> CountEventsAsync(string[] stackIds)
    {
        // A search does not see the events that were added since the last refresh.
        var refresh = await _elasticClient.Indices.RefreshAsync(GetEventIndexPattern());
        _logger.LogRequest(refresh);
        EventRepository.EnsureComplete(refresh.Shards, timedOut: false, "refreshing events");
        if (!refresh.IsValidResponse)
            throw new DocumentException("Elasticsearch could not refresh the events.", refresh.ApiCallDetails?.OriginalException);

        var response = await SearchAsync<PersistentEvent>(s => s
            .Indices(GetEventIndexPattern())
            .Size(0)
            .TrackTotalHits(true)
            .Query(q => q.Terms(t => t.Field(f => f.StackId).Terms(ToTerms(stackIds)))), "counting the events of duplicate stacks");

        return response.Total;
    }

    // Elasticsearch rejects a terms query with more than 65,536 values.
    private static Query[] ToTermsQueries(Expression<Func<PersistentEvent, object?>> field, string[] ids) => ids.Chunk(10_000).Select(chunk => ToTermsQuery(field, chunk)).ToArray();

    private static Query ToTermsQuery(Expression<Func<PersistentEvent, object?>> field, string[] ids) => new TermsQuery { Field = Infer.Field(field), Terms = ToTerms(ids) };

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
