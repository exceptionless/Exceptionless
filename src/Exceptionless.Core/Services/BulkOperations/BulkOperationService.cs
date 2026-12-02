using Exceptionless.Core.Messaging.Models;
using Exceptionless.Core.Models.BackgroundTasks;
using Exceptionless.Core.Models.BulkOperations;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.Core.Services.BackgroundTasks;
using Foundatio.Caching;
using Foundatio.Lock;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Services.BulkOperations;

/// <summary>
/// The bulk specific part of background tasks: the registry of handlers and selection resolvers, counting and pinning a
/// selection, and the one-active-destructive-task-per-project rule. Storage, indexes and notifications are
/// <see cref="BackgroundTaskService"/>.
/// </summary>
public class BulkOperationService
{
    private readonly BackgroundTaskService _taskService;
    private readonly ICacheClient _cache;
    private readonly ILockProvider _lockProvider;
    private readonly IReadOnlyDictionary<string, IBulkOperationHandler> _handlers;
    private readonly IReadOnlyDictionary<BulkOperationEntity, IBulkSelectionResolver> _resolvers;
    private readonly TimeProvider _timeProvider;

    public BulkOperationService(BackgroundTaskService taskService, ICacheClient cache, ILockProvider lockProvider,
        IEnumerable<IBulkOperationHandler> handlers, IEnumerable<IBulkSelectionResolver> resolvers, TimeProvider timeProvider)
    {
        _taskService = taskService;
        _cache = cache;
        _lockProvider = lockProvider;
        _handlers = handlers.ToDictionary(h => h.Type, StringComparer.Ordinal);
        _resolvers = resolvers.ToDictionary(r => r.Entity);
        _timeProvider = timeProvider;
    }

    public IBulkOperationHandler? GetHandler(string type) => _handlers.GetValueOrDefault(type);

    /// <summary>
    /// Queues another run that continues from the saved cursor. The queue's retries cover a whole work item, so a long task
    /// continues in a new work item after a temporary error instead of using up the retries of the current one.
    /// </summary>
    public Task ContinueAsync(BulkOperationWorkItem workItem) => _taskService.ContinueAsync(workItem);

    public async Task<string?> GetPinnedSelectionAsync(string id)
    {
        var cached = await _cache.GetAsync<string>(BackgroundTaskService.GetPinnedSelectionCacheKey(id));
        return cached.HasValue ? cached.Value : null;
    }

    /// <summary>
    /// Stores and enqueues the task unless it conflicts with an active destructive task on the same project.
    /// The check and the write happen under a per-organization lock so two requests cannot both pass it.
    /// </summary>
    public async Task<BulkOperationCreateResult> CreateAsync(BackgroundTask task)
    {
        var handler = GetHandler(task.Type) ?? throw new ArgumentException($"Unknown bulk operation type '{task.Type}'.", nameof(task));
        var bulk = task.Bulk ?? throw new ArgumentException("A bulk task needs its bulk details.", nameof(task));

        task.CanCancel = true;

        // Count and pin the selection before taking the lock, so a slow search never holds up other requests.
        string? pinnedSelection = null;
        if (bulk.Selection.Kind is BulkOperationSelectionKind.Filter)
        {
            if (!_resolvers.TryGetValue(handler.Entity, out var resolver))
                throw new InvalidOperationException($"No selection resolver is registered for {handler.Entity}.");

            bulk.Selection.UtcCreatedBefore ??= _timeProvider.GetUtcNow().UtcDateTime;
            var preparation = await resolver.PrepareAsync(task, CancellationToken.None);
            if (!preparation.Check.IsOk)
                return BulkOperationCreateResult.Rejected(preparation.Check);

            task.Total = preparation.Total;
            pinnedSelection = preparation.PinnedState;
        }
        else
        {
            task.Total = bulk.Selection.Ids?.Count ?? 0;
        }

        task.Description = handler.Describe(task);

        await using var createLock = await _lockProvider.TryAcquireAsync(BackgroundTaskService.GetCreateLockResource(task.OrganizationId), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10));
        if (createLock is null)
            return BulkOperationCreateResult.Busy();

        if (handler.IsDestructive && IsFilterSelection(task))
        {
            var conflict = await FindConflictingTaskAsync(task);
            if (conflict is not null)
                return BulkOperationCreateResult.Conflicting(conflict);
        }

        await _taskService.AddAsync(task);
        if (pinnedSelection is not null)
            await _cache.SetAsync(BackgroundTaskService.GetPinnedSelectionCacheKey(task.Id), pinnedSelection, BackgroundTaskService.TaskLifetime);

        await _taskService.EnqueueAsync(task, new BulkOperationWorkItem
        {
            Description = task.Description,
            TaskId = task.Id,
            OrganizationId = task.OrganizationId,
            Type = task.Type
        });

        return BulkOperationCreateResult.Created(task);
    }

    /// <summary>
    /// Tells clients that a task can no longer run because its record is gone (for example the cache was cleared).
    /// The work item carries enough to publish a final state so the progress panel does not wait forever.
    /// </summary>
    public Task PublishLostAsync(BulkOperationWorkItem workItem)
    {
        return _taskService.PublishAsync(new BackgroundTaskUpdated
        {
            Description = workItem.Description ?? "Bulk operation",
            Id = workItem.TaskId,
            Message = "The operation's progress was lost and it could not continue.",
            OrganizationId = workItem.OrganizationId,
            Status = BackgroundTaskStatus.Failed,
            Type = workItem.Type ?? String.Empty,
            UpdatedUtc = _timeProvider.GetUtcNow().UtcDateTime
        });
    }

    /// <summary>
    /// Only destructive tasks that select by filter are limited to one at a time. Explicitly selected ids are a bounded set
    /// the user picked, like the single item endpoints, so they neither wait for a running filter task nor block one.
    /// </summary>
    private static bool IsFilterSelection(BackgroundTask task) => task.Bulk?.Selection.Kind is BulkOperationSelectionKind.Filter;

    private async Task<BackgroundTask?> FindConflictingTaskAsync(BackgroundTask candidate)
    {
        // Only active tasks can conflict, and every one of them is in the active index no matter how much history
        // the organization has.
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var indexEntriesToRemove = new List<string>();
        BackgroundTask? conflict = null;
        foreach (string id in await _taskService.GetActiveIdsAsync(candidate.OrganizationId))
        {
            // A stale entry can point at another organization's task; it never blocks or retires that task.
            var existing = await _taskService.GetAsync(id);
            if (existing is null || !existing.IsActive || !String.Equals(existing.OrganizationId, candidate.OrganizationId, StringComparison.Ordinal))
            {
                indexEntriesToRemove.Add(id);
                continue;
            }

            if (GetHandler(existing.Type) is not { IsDestructive: true } || !IsFilterSelection(existing))
                continue;

            // An organization wide task can touch every project, so it conflicts with any project's task.
            bool overlaps = existing.ProjectId is null || candidate.ProjectId is null || String.Equals(existing.ProjectId, candidate.ProjectId, StringComparison.Ordinal);
            if (!overlaps)
                continue;

            if (BackgroundTaskService.IsStale(existing, utcNow))
            {
                // Retire it before admitting a replacement, so a delayed delivery cannot run it alongside the new one.
                var retired = await _taskService.UpdateAsync(existing.Id, current =>
                {
                    if (!current.IsActive || !BackgroundTaskService.IsStale(current, utcNow))
                        return false;

                    current.Finish(BackgroundTaskStatus.Failed, "Stopped because it made no progress for two hours.", utcNow);
                    return true;
                });

                if (retired is null || !retired.IsActive)
                    continue;

                existing = retired;
            }

            conflict ??= existing;
        }

        if (indexEntriesToRemove.Count > 0)
            await _taskService.RemoveFromActiveIndexAsync(candidate.OrganizationId, indexEntriesToRemove);

        return conflict;
    }
}

public record BulkOperationCreateResult
{
    public BackgroundTask? Task { get; init; }
    public BackgroundTask? Conflict { get; init; }
    public bool IsBusy { get; init; }
    public BulkOperationCheckResult? Rejection { get; init; }

    public static BulkOperationCreateResult Created(BackgroundTask task) => new() { Task = task };
    public static BulkOperationCreateResult Conflicting(BackgroundTask conflict) => new() { Conflict = conflict };
    public static BulkOperationCreateResult Busy() => new() { IsBusy = true };
    public static BulkOperationCreateResult Rejected(BulkOperationCheckResult rejection) => new() { Rejection = rejection };
}
