using Exceptionless.Core.Extensions;
using Exceptionless.Core.Messaging.Models;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Repositories.Queries;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Lock;
using Foundatio.Messaging;
using Foundatio.Repositories;
using Foundatio.Repositories.Models;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Jobs.WorkItemHandlers;

/// <summary>
/// Moves a stack's events after it was merged or separated. Events that were being processed at that moment can still reach a
/// merged stack; the cleanup job moves those.
/// </summary>
public sealed class MoveStackEventsWorkItemHandler : WorkItemHandlerBase
{
    private readonly IStackRepository _stackRepository;
    private readonly IEventRepository _eventRepository;
    private readonly ICacheClient _cache;
    private readonly IMessagePublisher _publisher;
    private readonly ILockProvider _lockProvider;

    public MoveStackEventsWorkItemHandler(IStackRepository stackRepository, IEventRepository eventRepository, ICacheClient cache, IMessagePublisher publisher, ILockProvider lockProvider, ILoggerFactory loggerFactory) : base(loggerFactory)
    {
        _stackRepository = stackRepository;
        _eventRepository = eventRepository;
        _cache = cache;
        _publisher = publisher;
        _lockProvider = lockProvider;
    }

    public override Task<ILock?> GetWorkItemLockAsync(object workItem, CancellationToken cancellationToken = default)
        => _lockProvider.TryAcquireAsync(GetLockKey(((MoveStackEventsWorkItem)workItem).StackId), TimeSpan.FromMinutes(30), cancellationToken);

    public override async Task HandleItemAsync(WorkItemContext context)
    {
        var wi = context.GetData<MoveStackEventsWorkItem>()!;
        using var _ = Log.BeginScope(new ExceptionlessState().Organization(wi.OrganizationId).Project(wi.ProjectId));

        var stack = await _stackRepository.GetByIdAsync(wi.StackId, o => o.Cache(false).IncludeSoftDeletes());
        if (stack is null)
            return;

        long moved;
        if (stack.MergedIntoStackId is { } targetStackId)
        {
            // Separated and merged again since: the newer work item does the rest.
            if (wi.SeparatedFromMergeUtc is not null)
                return;

            moved = await _eventRepository.MoveToStackAsync(stack, targetStackId);
        }
        else
        {
            if (wi.SeparatedFromMergeUtc is not { } mergedUtc || stack.IsDeleted)
                return;

            string formerStackId = wi.TargetStackId;
            int missed = (int)await _eventRepository.CountSinceMergeAsync(stack, formerStackId, mergedUtc);
            moved = await _eventRepository.MoveFromStackAsync(stack, formerStackId);

            // That stack can be merged into another one by now, and may have taken the events along.
            var formerStack = await _stackRepository.GetByIdAsync(formerStackId, o => o.Cache(false).IncludeSoftDeletes());
            if (formerStack?.MergedIntoStackId is not null)
            {
                formerStackId = formerStack.MergedIntoStackId;
                missed += (int)await _eventRepository.CountSinceMergeAsync(stack, formerStackId, mergedUtc);
                moved += await _eventRepository.MoveFromStackAsync(stack, formerStackId);
            }

            if (missed > 0)
                await MoveCountsAsync(stack, formerStackId, missed);
        }

        await _cache.RemoveByPrefixAsync(EventStackFilterQueryBuilder.GetScopedCachePrefix(wi.OrganizationId, wi.ProjectId));
        await _publisher.PublishAsync(new EntityChanged
        {
            ChangeType = ChangeType.Saved,
            Type = nameof(Stack),
            Data = { { ExtendedEntityChanged.KnownKeys.OrganizationId, wi.OrganizationId }, { ExtendedEntityChanged.KnownKeys.ProjectId, wi.ProjectId } }
        });
        Log.LogInformation("Moved {EventCount} events of stack {StackId}: target={TargetStackId}", moved, wi.StackId, wi.TargetStackId);
    }

    private async Task MoveCountsAsync(Stack stack, string targetStackId, int count)
    {
        var (firstOccurrenceUtc, lastOccurrenceUtc) = await _eventRepository.GetOccurrenceDatesAsync(stack, []);
        await _stackRepository.IncrementEventCounterAsync(stack.OrganizationId, stack.ProjectId, stack.Id, firstOccurrenceUtc ?? stack.FirstOccurrence, lastOccurrenceUtc ?? stack.LastOccurrence, count);

        if (await _stackRepository.GetByIdAsync(targetStackId, o => o.Cache(false)) is { } target)
            await _stackRepository.IncrementEventCounterAsync(target.OrganizationId, target.ProjectId, target.Id, target.FirstOccurrence, target.LastOccurrence, -Math.Min(count, target.TotalOccurrences));
    }

    internal static string GetLockKey(string stackId) => String.Concat("Stack:", stackId, ":move-events");
}
