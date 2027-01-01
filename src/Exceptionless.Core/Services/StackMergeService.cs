using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.Core.Repositories;
using Foundatio.Jobs;
using Foundatio.Lock;
using Foundatio.Queues;
using Foundatio.Repositories;

namespace Exceptionless.Core.Services;

/// <summary>
/// Merges stacks that are the same problem, and separates them again. The merge is remembered: future events of every merged
/// stack go to the one that was kept. Callers have already verified that the actor may access the stacks.
/// </summary>
public sealed class StackMergeService
{
    /// <summary>How many stacks one request can merge into another.</summary>
    public const int MaximumSources = 50;

    /// <summary>How many signatures a stack can have. They're part of the stack, so every read of it loads them.</summary>
    public const int MaximumSignatures = 500;

    private static readonly TimeSpan _lockTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan _acquireTimeout = TimeSpan.FromSeconds(30);

    private readonly IStackRepository _stackRepository;
    private readonly IEventRepository _eventRepository;
    private readonly IQueue<WorkItemData> _workItemQueue;
    private readonly ILockProvider _lockProvider;

    public StackMergeService(IStackRepository stackRepository, IEventRepository eventRepository, IQueue<WorkItemData> workItemQueue, ILockProvider lockProvider)
    {
        _stackRepository = stackRepository;
        _eventRepository = eventRepository;
        _workItemQueue = workItemQueue;
        _lockProvider = lockProvider;
    }

    /// <summary>
    /// Merges the sources into the target, which keeps its title, status and link. Their events move in the background.
    /// </summary>
    /// <returns>Why the stacks can't be merged, or null when they were.</returns>
    public async Task<string?> MergeAsync(string projectId, string targetStackId, IReadOnlyCollection<string> sourceStackIds)
    {
        string[] sourceIds = sourceStackIds.Where(id => !String.Equals(id, targetStackId, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).ToArray();
        if (sourceIds.Length == 0)
            return "Choose at least two stacks to merge.";

        if (sourceIds.Length > MaximumSources)
            return $"Merge at most {MaximumSources} stacks at a time.";

        await using var mergeLock = await _lockProvider.TryAcquireAsync(GetLockKey(projectId), _lockTimeout, _acquireTimeout);
        if (mergeLock is null)
            return "Other stacks of this project are being merged. Try again in a moment.";

        var stacks = await _stackRepository.GetByIdsAsync([targetStackId, .. sourceIds], o => o.Cache(false));
        var target = stacks.FirstOrDefault(s => String.Equals(s.Id, targetStackId, StringComparison.Ordinal));
        var sources = stacks.Where(s => !ReferenceEquals(s, target)).ToList();
        if (target is null || sources.Count != sourceIds.Length || stacks.Any(s => s.IsDeleted))
            return "One of the stacks no longer exists.";

        if (stacks.Any(s => !String.Equals(s.ProjectId, projectId, StringComparison.Ordinal)))
            return "Only stacks of the same project can be merged.";

        if (sources.Any(s => !String.Equals(s.Type, target.Type, StringComparison.OrdinalIgnoreCase)))
            return "Only stacks of the same type can be merged.";

        if (stacks.Sum(s => s.GetSignatures().Count()) > MaximumSignatures)
            return "These stacks hold too many kinds of events to merge. Use a stacking rule instead.";

        var alreadyMerged = await _stackRepository.GetMergedStacksAsync(projectId, sources.Select(s => s.Id).ToList());
        await _stackRepository.MergeAsync(target, sources, alreadyMerged);

        foreach (var source in sources)
        {
            await _workItemQueue.EnqueueAsync(new MoveStackEventsWorkItem
            {
                OrganizationId = source.OrganizationId,
                ProjectId = source.ProjectId,
                StackId = source.Id,
                TargetStackId = target.Id
            });
        }

        return null;
    }

    /// <summary>
    /// Undoes the merge of a stack: it comes back with the status it had, gets its own events again, and isn't suggested as a
    /// duplicate anymore.
    /// </summary>
    /// <returns>Why the stack can't be separated, or null when it was.</returns>
    public async Task<string?> SeparateAsync(string projectId, string targetStackId, string mergedStackId)
    {
        await using var mergeLock = await _lockProvider.TryAcquireAsync(GetLockKey(projectId), _lockTimeout, _acquireTimeout);
        if (mergeLock is null)
            return "Other stacks of this project are being merged. Try again in a moment.";

        var target = await _stackRepository.GetByIdAsync(targetStackId, o => o.Cache(false));
        var mergedStacks = await _stackRepository.GetMergedStacksAsync(projectId, [targetStackId]);
        var merged = mergedStacks.FirstOrDefault(s => String.Equals(s.Id, mergedStackId, StringComparison.Ordinal));
        if (target is null || target.IsDeleted || merged is null)
            return "The stack isn't merged into this one.";

        // Stacks that were merged into this one before it was merged go along with it.
        var mergedBefore = mergedStacks.Where(s => !ReferenceEquals(s, merged) && merged.HasSignature(s.SignatureHash)).ToList();
        var mergedUtc = merged.MergedUtc;
        var (firstOccurrenceUtc, lastOccurrenceUtc) = await _eventRepository.GetOccurrenceDatesAsync(target, merged.GetSignatures().ToList());
        await _stackRepository.SeparateAsync(target, merged, mergedBefore, firstOccurrenceUtc, lastOccurrenceUtc);

        await _workItemQueue.EnqueueAsync(new MoveStackEventsWorkItem
        {
            OrganizationId = merged.OrganizationId,
            ProjectId = merged.ProjectId,
            StackId = merged.Id,
            TargetStackId = target.Id,
            SeparatedFromMergeUtc = mergedUtc
        });

        return null;
    }

    internal static string GetLockKey(string projectId) => String.Concat("Project:", projectId, ":merge-stacks");
}
