using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Stacking;
using Exceptionless.DateTimeExtensions;
using Foundatio.Caching;
using Foundatio.Repositories;

namespace Exceptionless.Core.Services;

/// <summary>A stack that looks like the same problem as another one, and why.</summary>
public sealed record StackDuplicate(Stack Stack, double Score, IReadOnlyList<string> Reasons);

/// <summary>Stacks of one project that look like one problem.</summary>
/// <param name="Stack">The one with the most events, which the others would be merged into.</param>
/// <param name="Duplicates">The others, most certain first.</param>
public sealed record StackDuplicateGroup(Stack Stack, IReadOnlyList<StackDuplicate> Duplicates);

/// <summary>
/// Suggests stacks to merge. People decide: a suggestion is a guess, so nothing is merged without someone saying so.
/// Callers have already verified that the actor may access the stack or organization.
/// </summary>
public sealed class StackDuplicateService
{
    /// <summary>How many recent stacks are compared.</summary>
    internal const int MaximumComparedStacks = 1000;

    public const int MaximumDuplicates = 10;
    public const int MaximumGroups = 50;

    /// <summary>Stacks that haven't had an event for this long aren't suggested.</summary>
    private static readonly TimeSpan _recent = TimeSpan.FromDays(30);
    private static readonly TimeSpan _groupsExpiration = TimeSpan.FromMinutes(5);
    private static readonly IReadOnlyCollection<string> _types = [Stack.KnownTypes.Error, Stack.KnownTypes.Log];
    private static readonly IReadOnlyCollection<StackStatus> _activeStatuses = [StackStatus.Open, StackStatus.Regressed];

    private readonly IStackRepository _stackRepository;
    private readonly ICacheClient _cache;
    private readonly TimeProvider _timeProvider;

    public StackDuplicateService(IStackRepository stackRepository, ICacheClient cache, TimeProvider timeProvider)
    {
        _stackRepository = stackRepository;
        _cache = cache;
        _timeProvider = timeProvider;
    }

    /// <summary>The recent stacks that look like the same problem as the stack, whatever their status, most certain first.</summary>
    public async Task<IReadOnlyList<StackDuplicate>> GetDuplicatesAsync(Stack stack)
    {
        if (!CanHaveDuplicates(stack))
            return [];

        // A fixed stack is compared with what was there at the time, including what still happens.
        var sinceUtc = stack.LastOccurrence.Subtract(_recent);
        var stacks = await _stackRepository.GetForComparisonAsync(stack.OrganizationId, stack.ProjectId, [stack.Type], sinceUtc, MaximumComparedStacks, stack.LastOccurrence.Add(_recent));
        var similarity = new StackSimilarity(stack);
        return GetDuplicates(similarity, stacks.Select(s => new StackSimilarity(s))).Take(MaximumDuplicates).ToList();
    }

    /// <summary>Groups of open stacks that look like one problem, with the most events first.</summary>
    public async Task<IReadOnlyList<StackDuplicateGroup>> GetGroupsAsync(string organizationId, string? projectId = null)
    {
        var groups = await GetGroupsFromCacheAsync(organizationId, projectId);
        if (groups.Count == 0)
            return [];

        // Someone may have merged, fixed or ignored some of them since.
        var ids = groups.SelectMany(g => g.Duplicates.Select(d => d.StackId).Append(g.StackId)).Distinct(StringComparer.Ordinal).ToList();
        var stacks = (await _stackRepository.GetByIdsAsync(new Ids(ids), o => o.Cache())).Where(s => IsActive(s)).ToDictionary(s => s.Id, StringComparer.Ordinal);

        var results = new List<StackDuplicateGroup>(groups.Count);
        foreach (var group in groups)
        {
            if (!stacks.TryGetValue(group.StackId, out var stack))
                continue;

            var duplicates = group.Duplicates
                .Where(d => stacks.TryGetValue(d.StackId, out var duplicate) && !stack.IsNotDuplicateOf(duplicate))
                .Select(d => new StackDuplicate(stacks[d.StackId], d.Score, d.Reasons))
                .ToList();

            if (duplicates.Count > 0)
                results.Add(new StackDuplicateGroup(stack, duplicates));
        }

        return results;
    }

    /// <summary>Call this when stacks can be suggested again. The cached groups leave them out, and only ever lose stacks.</summary>
    public Task ResetGroupsAsync(string organizationId, string projectId)
        => _cache.RemoveAllAsync([GetGroupsCacheKey(organizationId, null), GetGroupsCacheKey(organizationId, projectId)]);

    private async Task<IReadOnlyCollection<CachedGroup>> GetGroupsFromCacheAsync(string organizationId, string? projectId)
    {
        string cacheKey = GetGroupsCacheKey(organizationId, projectId);
        var cached = await _cache.GetAsync<List<CachedGroup>>(cacheKey);
        if (cached is { HasValue: true, Value: not null })
            return cached.Value;

        var sinceUtc = _timeProvider.GetUtcNow().UtcDateTime.Subtract(_recent);
        var stacks = await _stackRepository.GetForComparisonAsync(organizationId, projectId, _types, sinceUtc, MaximumComparedStacks, statuses: _activeStatuses);
        var groups = FindGroups(stacks)
            .Select(g => new CachedGroup(g.Stack.Id, g.Duplicates.Select(d => new CachedDuplicate(d.Stack.Id, d.Score, d.Reasons)).ToList()))
            .ToList();

        await _cache.SetAsync(cacheKey, groups, _groupsExpiration);
        return groups;
    }

    /// <summary>
    /// Each group is the stack with the most events and those that look like it. Stacks are never put together because both
    /// look like a third one, which would chain different problems into one group.
    /// </summary>
    internal static IReadOnlyList<StackDuplicateGroup> FindGroups(IReadOnlyCollection<Stack> stacks)
    {
        var groups = new List<StackDuplicateGroup>();
        foreach (var projectStacks in stacks.Where(CanHaveDuplicates).GroupBy(s => (s.ProjectId, s.Type)))
        {
            var remaining = projectStacks.OrderByDescending(s => s.TotalOccurrences).ThenBy(s => s.FirstOccurrence).Select(s => new StackSimilarity(s)).ToList();
            while (remaining.Count > 1)
            {
                var stack = remaining[0];
                remaining.RemoveAt(0);
                var duplicates = GetDuplicates(stack, remaining).Take(StackMergeService.MaximumSources).ToList();
                if (duplicates.Count == 0)
                    continue;

                groups.Add(new StackDuplicateGroup(stack.Stack, duplicates));
                var grouped = duplicates.Select(d => d.Stack.Id).ToHashSet(StringComparer.Ordinal);
                remaining.RemoveAll(s => grouped.Contains(s.Stack.Id));
            }
        }

        return groups
            .OrderByDescending(g => g.Duplicates.Max(d => d.Score))
            .ThenByDescending(g => g.Stack.TotalOccurrences + g.Duplicates.Sum(d => (long)d.Stack.TotalOccurrences))
            .Take(MaximumGroups)
            .ToList();
    }

    private static IEnumerable<StackDuplicate> GetDuplicates(StackSimilarity stack, IEnumerable<StackSimilarity> others)
        => others
            .Where(o => !String.Equals(o.Stack.Id, stack.Stack.Id, StringComparison.Ordinal) && !o.Stack.IsNotDuplicateOf(stack.Stack))
            .Select(o => (o.Stack, Match: stack.Compare(o)))
            .Where(d => d.Match is not null)
            .OrderByDescending(d => d.Match!.Score)
            .ThenByDescending(d => d.Stack.TotalOccurrences)
            .Select(d => new StackDuplicate(d.Stack, d.Match!.Score, d.Match.Reasons));

    private static bool CanHaveDuplicates(Stack stack) => _types.Contains(stack.Type, StringComparer.Ordinal);

    private static bool IsActive(Stack stack) => _activeStatuses.Contains(stack.Status);

    internal static string GetGroupsCacheKey(string organizationId, string? projectId)
        => projectId is null ? $"Organization:{organizationId}:duplicate-stacks" : $"Organization:{organizationId}:Project:{projectId}:duplicate-stacks";

    internal sealed record CachedGroup(string StackId, List<CachedDuplicate> Duplicates);

    internal sealed record CachedDuplicate(string StackId, double Score, IReadOnlyList<string> Reasons);
}
