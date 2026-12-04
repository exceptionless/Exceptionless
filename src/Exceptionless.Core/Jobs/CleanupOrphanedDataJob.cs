using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Aggregations;
using Elastic.Clients.Elasticsearch.Core.ReindexRethrottle;
using Elastic.Clients.Elasticsearch.QueryDsl;
using Elastic.Transport.Products.Elasticsearch;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Repositories.Configuration;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Lock;
using Foundatio.Repositories;
using Foundatio.Repositories.Elasticsearch.Extensions;
using Foundatio.Repositories.Elasticsearch.Utility;
using Foundatio.Repositories.Extensions;
using Foundatio.Repositories.Models;
using Foundatio.Resilience;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace Exceptionless.Core.Jobs;

public sealed record CleanupOrphanedDataJobOptions(bool IncludeAllHistory);

[Job(Description = "Deletes orphaned data.", IsContinuous = false)]
public class CleanupOrphanedDataJob : JobWithLockBase, IHealthCheck
{
    // Keep this aligned with the cron registrations in Bootstrapper and Exceptionless.Job.
    private static readonly TimeSpan ScheduledInterval = TimeSpan.FromHours(8);
    private static readonly TimeSpan LockLeaseDuration = TimeSpan.FromHours(2);
    private static readonly TimeSpan HealthCheckGracePeriod = TimeSpan.FromHours(1);
    private static readonly TimeSpan SuccessfulRunHealthWindow = ScheduledInterval + HealthCheckGracePeriod;
    private static readonly TimeSpan ActiveRunProgressHealthWindow = LockLeaseDuration + HealthCheckGracePeriod;
    private static readonly TimeSpan OrphanedEventLookback = TimeSpan.FromDays(3);
    private readonly bool _includeAllHistory;
    private readonly object _healthStateLock = new();
    private readonly ExceptionlessElasticConfiguration _config;
    private readonly ElasticsearchClient _elasticClient;
    private readonly IStackRepository _stackRepository;
    private readonly IProjectRepository _projectRepository;
    private readonly IOrganizationRepository _organizationRepository;
    private readonly IEventRepository _eventRepository;
    private readonly ICacheClient _cacheClient;
    private readonly ILockProvider _lockProvider;
    private DateTime? _lastSuccessfulRunUtc;
    private DateTime? _lastRunProgressUtc;
    private bool _hasRunAttempted;
    private bool _isRunning;

    public CleanupOrphanedDataJob(ExceptionlessElasticConfiguration config, IStackRepository stackRepository,
        IProjectRepository projectRepository, IOrganizationRepository organizationRepository,
        IEventRepository eventRepository, ICacheClient cacheClient, ILockProvider lockProvider,
        TimeProvider timeProvider,
        IResiliencePolicyProvider resiliencePolicyProvider,
        ILoggerFactory loggerFactory,
        CleanupOrphanedDataJobOptions? options = null
    ) : base(timeProvider, resiliencePolicyProvider, loggerFactory)
    {
        _includeAllHistory = options?.IncludeAllHistory == true;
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
        return _lockProvider.TryAcquireAsync(nameof(CleanupOrphanedDataJob), LockLeaseDuration, cancellationToken);
    }

    protected override async Task<JobResult> RunInternalAsync(JobContext context)
    {
        MarkRunStarted();
        bool completedSuccessfully = false;
        try
        {
            var orphanedEventCutoffUtc = GetOrphanedEventCutoffUtc();
            await DeleteOrphanedEventsByStackAsync(context, orphanedEventCutoffUtc);
            await DeleteOrphanedEventsByProjectAsync(context, orphanedEventCutoffUtc);
            await DeleteOrphanedEventsByOrganizationAsync(context, orphanedEventCutoffUtc);

            await FixDuplicateStacks(context);

            completedSuccessfully = true;
            return JobResult.Success;
        }
        finally
        {
            MarkRunFinished(completedSuccessfully);
        }
    }

    public Task DeleteOrphanedEventsByStackAsync(JobContext context)
    {
        return DeleteOrphanedEventsByStackAsync(context, GetOrphanedEventCutoffUtc());
    }

    private async Task DeleteOrphanedEventsByStackAsync(JobContext context, DateTime? orphanedEventCutoffUtc)
    {
        // get approximate number of unique stack ids
        var stackCardinality = await _elasticClient.SearchAsync<PersistentEvent>(s => s
            .Indices(GetEventIndexPattern())
            .Size(0)
            .Query(q => OrphanedEventQuery(q, orphanedEventCutoffUtc))
            .AddAggregation("cardinality_stack_id", a => a.Cardinality(c => c.Field(f => f.StackId).PrecisionThreshold(40000))));
        _logger.LogRequest(stackCardinality);
        EnsureValidSearchResponse(stackCardinality, "getting stack cardinality");

        double? uniqueStackIdCount = stackCardinality.Aggregations?.GetCardinality("cardinality_stack_id")?.Value;
        if (!uniqueStackIdCount.HasValue || uniqueStackIdCount.Value <= 0)
            return;

        // break into batches of 500
        const int batchSize = 500;
        int buckets = (int)uniqueStackIdCount.Value / batchSize;
        buckets = Math.Max(1, buckets);
        long totalDeletedEventCount = 0;
        int totalStackIds = 0;

        for (int batchNumber = 0; batchNumber < buckets; batchNumber++)
        {
            await RenewLockAsync(context);

            var stackIdTerms = await _elasticClient.SearchAsync<PersistentEvent>(s => s
                .Indices(GetEventIndexPattern())
                .Size(0)
                .Query(q => OrphanedEventQuery(q, orphanedEventCutoffUtc))
                .AddAggregation("terms_stack_id", a => a.Terms(c => c.Field(f => f.StackId).Include(new TermsInclude(batchNumber, buckets)).Size(batchSize * 2))));
            _logger.LogRequest(stackIdTerms);
            EnsureValidSearchResponse(stackIdTerms, "getting stack ids");

            string[] stackIds = stackIdTerms.Aggregations?.GetStringTerms("terms_stack_id")?.Buckets.Select(b => b.Key.ToString()!).ToArray() ?? [];
            if (stackIds.Length == 0)
                continue;

            totalStackIds += stackIds.Length;

            var stacks = await _stackRepository.GetByIdsAsync(stackIds, o => o.ImmediateConsistency());
            var foundStackIds = stacks.Select(stack => stack.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string[] missingStackIds = stackIds.Where(stackId => !foundStackIds.Contains(stackId)).ToArray();

            if (missingStackIds.Length == 0)
            {
                _logger.LogInformation("{BatchNumber}/{BatchCount}: Did not find any missing stacks out of {StackIdCount}", batchNumber, buckets, stackIds.Length);
                continue;
            }

            _logger.LogInformation("{BatchNumber}/{BatchCount}: Found {MissingStackIdCount} missing stack IDs {MissingStackIds} out of {StackIdCount}", batchNumber, buckets, missingStackIds.Length, missingStackIds, stackIds.Length);
            var deleteResponse = await _elasticClient.DeleteByQueryAsync<PersistentEvent>(r => r
                .Indices(GetEventIndexPattern())
                .Conflicts(Conflicts.Proceed)
                .Query(q => q.Bool(b => b.Filter(
                    f => f.Terms(t => t.Field(e => e.StackId).Terms(new TermsQueryField(missingStackIds.Select(id => FieldValueHelper.ToFieldValue(id)).ToList()))),
                    f => OrphanedEventQuery(f, orphanedEventCutoffUtc)))));
            _logger.LogRequest(deleteResponse);
            EnsureValidDeleteResponse(deleteResponse, "deleting events with missing stacks");
            totalDeletedEventCount += deleteResponse.Deleted ?? 0;
        }

        _logger.LogInformation("Deleted {DeletedEventCount} events referencing missing stacks out of {StackIdCount} distinct stack IDs (ingest cutoff {OrphanedEventCutoffUtc})", totalDeletedEventCount, totalStackIds, orphanedEventCutoffUtc);
    }

    public Task DeleteOrphanedEventsByProjectAsync(JobContext context)
    {
        return DeleteOrphanedEventsByProjectAsync(context, GetOrphanedEventCutoffUtc());
    }

    private async Task DeleteOrphanedEventsByProjectAsync(JobContext context, DateTime? orphanedEventCutoffUtc)
    {
        // get approximate number of unique project ids
        var projectCardinality = await _elasticClient.SearchAsync<PersistentEvent>(s => s
            .Indices(GetEventIndexPattern())
            .Size(0)
            .Query(q => OrphanedEventQuery(q, orphanedEventCutoffUtc))
            .AddAggregation("cardinality_project_id", a => a.Cardinality(c => c.Field(f => f.ProjectId).PrecisionThreshold(40000))));
        _logger.LogRequest(projectCardinality);
        EnsureValidSearchResponse(projectCardinality, "getting project cardinality");

        double? uniqueProjectIdCount = projectCardinality.Aggregations?.GetCardinality("cardinality_project_id")?.Value;
        if (!uniqueProjectIdCount.HasValue || uniqueProjectIdCount.Value <= 0)
            return;

        // break into batches of 500
        const int batchSize = 500;
        int buckets = (int)uniqueProjectIdCount.Value / batchSize;
        buckets = Math.Max(1, buckets);
        long totalDeletedEventCount = 0;
        int totalProjectIds = 0;

        for (int batchNumber = 0; batchNumber < buckets; batchNumber++)
        {
            await RenewLockAsync(context);

            var projectIdTerms = await _elasticClient.SearchAsync<PersistentEvent>(s => s
                .Indices(GetEventIndexPattern())
                .Size(0)
                .Query(q => OrphanedEventQuery(q, orphanedEventCutoffUtc))
                .AddAggregation("terms_project_id", a => a.Terms(c => c.Field(f => f.ProjectId).Include(new TermsInclude(batchNumber, buckets)).Size(batchSize * 2))));
            _logger.LogRequest(projectIdTerms);
            EnsureValidSearchResponse(projectIdTerms, "getting project ids");

            string[] projectIds = projectIdTerms.Aggregations?.GetStringTerms("terms_project_id")?.Buckets.Select(b => b.Key.ToString()!).ToArray() ?? [];
            if (projectIds.Length == 0)
                continue;

            totalProjectIds += projectIds.Length;

            var projects = await _projectRepository.GetByIdsAsync(projectIds, o => o.ImmediateConsistency());
            var foundProjectIds = projects.Select(project => project.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string[] missingProjectIds = projectIds.Where(projectId => !foundProjectIds.Contains(projectId)).ToArray();

            if (missingProjectIds.Length == 0)
            {
                _logger.LogInformation("{BatchNumber}/{BatchCount}: Did not find any missing projects out of {ProjectIdCount}", batchNumber, buckets, projectIds.Length);
                continue;
            }

            _logger.LogInformation("{BatchNumber}/{BatchCount}: Found {MissingProjectIdCount} missing project IDs {MissingProjectIds} out of {ProjectIdCount}", batchNumber, buckets, missingProjectIds.Length, missingProjectIds, projectIds.Length);
            var deleteResponse = await _elasticClient.DeleteByQueryAsync<PersistentEvent>(r => r
                .Indices(GetEventIndexPattern())
                .Conflicts(Conflicts.Proceed)
                .Query(q => q.Bool(b => b.Filter(
                    f => f.Terms(t => t.Field(e => e.ProjectId).Terms(new TermsQueryField(missingProjectIds.Select(id => FieldValueHelper.ToFieldValue(id)).ToList()))),
                    f => OrphanedEventQuery(f, orphanedEventCutoffUtc)))));
            _logger.LogRequest(deleteResponse);
            EnsureValidDeleteResponse(deleteResponse, "deleting events with missing projects");
            totalDeletedEventCount += deleteResponse.Deleted ?? 0;
        }

        _logger.LogInformation("Deleted {DeletedEventCount} events referencing missing projects out of {ProjectIdCount} distinct project IDs (ingest cutoff {OrphanedEventCutoffUtc})", totalDeletedEventCount, totalProjectIds, orphanedEventCutoffUtc);
    }

    public Task DeleteOrphanedEventsByOrganizationAsync(JobContext context)
    {
        return DeleteOrphanedEventsByOrganizationAsync(context, GetOrphanedEventCutoffUtc());
    }

    private async Task DeleteOrphanedEventsByOrganizationAsync(JobContext context, DateTime? orphanedEventCutoffUtc)
    {
        // get approximate number of unique organization ids
        var organizationCardinality = await _elasticClient.SearchAsync<PersistentEvent>(s => s
            .Indices(GetEventIndexPattern())
            .Size(0)
            .Query(q => OrphanedEventQuery(q, orphanedEventCutoffUtc))
            .AddAggregation("cardinality_organization_id", a => a.Cardinality(c => c.Field(f => f.OrganizationId).PrecisionThreshold(40000))));
        _logger.LogRequest(organizationCardinality);
        EnsureValidSearchResponse(organizationCardinality, "getting organization cardinality");

        double? uniqueOrganizationIdCount = organizationCardinality.Aggregations?.GetCardinality("cardinality_organization_id")?.Value;
        if (!uniqueOrganizationIdCount.HasValue || uniqueOrganizationIdCount.Value <= 0)
            return;

        // break into batches of 500
        const int batchSize = 500;
        int buckets = (int)uniqueOrganizationIdCount.Value / batchSize;
        buckets = Math.Max(1, buckets);
        long totalDeletedEventCount = 0;
        int totalOrganizationIds = 0;

        for (int batchNumber = 0; batchNumber < buckets; batchNumber++)
        {
            await RenewLockAsync(context);

            var organizationIdTerms = await _elasticClient.SearchAsync<PersistentEvent>(s => s
                .Indices(GetEventIndexPattern())
                .Size(0)
                .Query(q => OrphanedEventQuery(q, orphanedEventCutoffUtc))
                .AddAggregation("terms_organization_id", a => a.Terms(c => c.Field(f => f.OrganizationId).Include(new TermsInclude(batchNumber, buckets)).Size(batchSize * 2))));
            _logger.LogRequest(organizationIdTerms);
            EnsureValidSearchResponse(organizationIdTerms, "getting organization ids");

            string[] organizationIds = organizationIdTerms.Aggregations?.GetStringTerms("terms_organization_id")?.Buckets.Select(b => b.Key.ToString()!).ToArray() ?? [];
            if (organizationIds.Length == 0)
                continue;

            totalOrganizationIds += organizationIds.Length;

            var organizations = await _organizationRepository.GetByIdsAsync(organizationIds, o => o.ImmediateConsistency());
            var foundOrganizationIds = organizations.Select(organization => organization.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string[] missingOrganizationIds = organizationIds.Where(organizationId => !foundOrganizationIds.Contains(organizationId)).ToArray();

            if (missingOrganizationIds.Length == 0)
            {
                _logger.LogInformation("{BatchNumber}/{BatchCount}: Did not find any missing organizations out of {OrganizationIdCount}", batchNumber, buckets, organizationIds.Length);
                continue;
            }

            _logger.LogInformation("{BatchNumber}/{BatchCount}: Found {MissingOrganizationIdCount} missing organization IDs {MissingOrganizationIds} out of {OrganizationIdCount}", batchNumber, buckets, missingOrganizationIds.Length, missingOrganizationIds, organizationIds.Length);
            var deleteResponse = await _elasticClient.DeleteByQueryAsync<PersistentEvent>(r => r
                .Indices(GetEventIndexPattern())
                .Conflicts(Conflicts.Proceed)
                .Query(q => q.Bool(b => b.Filter(
                    f => f.Terms(t => t.Field(e => e.OrganizationId).Terms(new TermsQueryField(missingOrganizationIds.Select(id => FieldValueHelper.ToFieldValue(id)).ToList()))),
                    f => OrphanedEventQuery(f, orphanedEventCutoffUtc)))));
            _logger.LogRequest(deleteResponse);
            EnsureValidDeleteResponse(deleteResponse, "deleting events with missing organizations");
            totalDeletedEventCount += deleteResponse.Deleted ?? 0;
        }

        _logger.LogInformation("Deleted {DeletedEventCount} events referencing missing organizations out of {OrganizationIdCount} distinct organization IDs (ingest cutoff {OrphanedEventCutoffUtc})", totalDeletedEventCount, totalOrganizationIds, orphanedEventCutoffUtc);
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
        EnsureValidSearchResponse(duplicateStackAgg, "getting duplicate stacks");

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

            var refreshResponse = await _elasticClient.Indices.RefreshAsync(_config.Stacks.VersionedName);
            EnsureValidResponse(refreshResponse, "refreshing stacks");
            duplicateStackAgg = await _elasticClient.SearchAsync<Stack>(q => q
                .Indices(_config.Stacks.VersionedName)
                .Query(q => q.QueryString(qs => qs.Query("is_deleted:false")))
                .Size(0)
                .AddAggregation("stacks", a => a.Terms(t => t.Field(f => f.DuplicateSignature).MinDocCount(2).Size(10000))));
            _logger.LogRequest(duplicateStackAgg, LogLevel.Trace);
            EnsureValidSearchResponse(duplicateStackAgg, "getting duplicate stacks");

            buckets = duplicateStackAgg.Aggregations?.GetStringTerms("stacks")?.Buckets.ToList() ?? [];
            total += buckets.Count;
            batch++;

            _logger.LogInformation("Done de-duping stacks: Total={Processed}/{Total} Errors={ErrorCount}", processed, total, error);
            await _cacheClient.RemoveByPrefixAsync(nameof(Stack));
        }
    }

    private async Task RenewLockAsync(JobContext context)
    {
        await context.RenewLockAsync();

        lock (_healthStateLock)
        {
            if (_isRunning)
                _lastRunProgressUtc = _timeProvider.GetUtcNow().UtcDateTime;
        }
    }

    private static void EnsureValidResponse(ElasticsearchResponse response, string operation)
    {
        if (!response.IsValidResponse)
            throw new ApplicationException($"Error {operation}: {response.DebugInformation}", response.ApiCallDetails.OriginalException);
    }

    internal static void EnsureValidSearchResponse<T>(SearchResponse<T> response, string operation)
    {
        if (response.TimedOut)
            throw new ApplicationException($"Error {operation}: Elasticsearch timed out before completing the search.");

        int failedShards = response.Shards?.Failed ?? 0;
        if (failedShards > 0)
            throw new ApplicationException($"Error {operation}: Elasticsearch reported {failedShards} failed search shards.");

        EnsureValidResponse(response, operation);
    }

    internal static void EnsureValidDeleteResponse(DeleteByQueryResponse response, string operation)
    {
        if (response.Failures is { Count: > 0 })
            throw new ApplicationException($"Error {operation}: Elasticsearch reported {response.Failures.Count} unrecoverable delete failures.");

        if (response.TimedOut.GetValueOrDefault())
            throw new ApplicationException($"Error {operation}: Elasticsearch timed out before completing the delete.");

        EnsureValidResponse(response, operation);
    }

    private DateTime? GetOrphanedEventCutoffUtc()
    {
        return _includeAllHistory ? null : _timeProvider.GetUtcNow().UtcDateTime.Subtract(OrphanedEventLookback);
    }

    private static QueryDescriptor<PersistentEvent> OrphanedEventQuery(QueryDescriptor<PersistentEvent> query, DateTime? orphanedEventCutoffUtc)
    {
        return orphanedEventCutoffUtc.HasValue
            ? query.Range(r => r.Date(d => d.Field(e => e.CreatedUtc).Gte(orphanedEventCutoffUtc.Value)))
            : query.MatchAll();
    }

    private string GetEventIndexPattern()
    {
        return $"{_config.Events.VersionedName}-*";
    }

    private void MarkRunStarted()
    {
        lock (_healthStateLock)
        {
            _hasRunAttempted = true;
            _isRunning = true;
            _lastRunProgressUtc = _timeProvider.GetUtcNow().UtcDateTime;
        }
    }

    private void MarkRunFinished(bool completedSuccessfully)
    {
        lock (_healthStateLock)
        {
            if (completedSuccessfully)
                _lastSuccessfulRunUtc = _timeProvider.GetUtcNow().UtcDateTime;

            _isRunning = false;
        }
    }

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        DateTime? lastSuccessfulRunUtc;
        bool hasRunAttempted;
        lock (_healthStateLock)
        {
            if (_isRunning)
            {
                if (_lastRunProgressUtc.HasValue && utcNow.Subtract(_lastRunProgressUtc.Value) <= ActiveRunProgressHealthWindow)
                    return Task.FromResult(HealthCheckResult.Healthy("Job is running and has reported progress in the last 3 hours."));

                return Task.FromResult(HealthCheckResult.Unhealthy("Job is running but has not reported progress in the last 3 hours."));
            }

            lastSuccessfulRunUtc = _lastSuccessfulRunUtc;
            hasRunAttempted = _hasRunAttempted;
        }

        if (!lastSuccessfulRunUtc.HasValue)
        {
            return Task.FromResult(hasRunAttempted
                ? HealthCheckResult.Unhealthy("Job has not completed successfully yet.")
                : HealthCheckResult.Healthy("Job has not run yet."));
        }

        if (utcNow.Subtract(lastSuccessfulRunUtc.Value) > SuccessfulRunHealthWindow)
            return Task.FromResult(HealthCheckResult.Unhealthy("Job has not completed successfully in the last 9 hours."));

        return Task.FromResult(HealthCheckResult.Healthy("Job has completed successfully in the last 9 hours."));
    }
}
