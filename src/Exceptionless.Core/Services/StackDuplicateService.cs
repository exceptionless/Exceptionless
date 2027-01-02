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

/// <summary>Two stacks that Exie thinks are one problem.</summary>
public sealed record AssistantDuplicate(string StackId, string OtherStackId, string Reason);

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

    /// <summary>How many pairs that Exie found are kept for a project.</summary>
    internal const int MaximumAssistantDuplicates = 50;

    /// <summary>Stacks that haven't had an event for this long aren't suggested.</summary>
    private static readonly TimeSpan _recent = TimeSpan.FromDays(30);
    private static readonly TimeSpan _groupsExpiration = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan _assistantExpiration = TimeSpan.FromDays(30);
    private static readonly IReadOnlyCollection<string> _types = [Stack.KnownTypes.Error, Stack.KnownTypes.Log];
    private static readonly IReadOnlyCollection<StackStatus> _activeStatuses = [StackStatus.Open, StackStatus.Regressed];

    private readonly IStackRepository _stackRepository;
    private readonly IProjectRepository _projectRepository;
    private readonly ICacheClient _cache;
    private readonly TimeProvider _timeProvider;

    public StackDuplicateService(IStackRepository stackRepository, IProjectRepository projectRepository, ICacheClient cache, TimeProvider timeProvider)
    {
        _stackRepository = stackRepository;
        _projectRepository = projectRepository;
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
        var duplicates = GetDuplicates(similarity, stacks.Select(s => new StackSimilarity(s))).Take(MaximumDuplicates).ToList();
        var found = (await GetAssistantDuplicatesAsync(stack.OrganizationId)).GetValueOrDefault(stack.ProjectId)?
            .Where(d => IsPairOf(d, stack)).ToDictionary(d => GetOtherId(d, stack), d => d.Reason, StringComparer.Ordinal);
        if (found is not { Count: > 0 })
            return duplicates;

        var others = await _stackRepository.GetByIdsAsync(new Ids(found.Keys.Except(duplicates.Select(d => d.Stack.Id), StringComparer.Ordinal)), o => o.Cache());
        return duplicates.Concat(others.Where(o => !o.IsNotDuplicateOf(stack)).Select(o => new StackDuplicate(o, 0, [found[o.Id]]))).ToList();
    }

    /// <summary>Groups of open stacks that look like one problem, with the most events first.</summary>
    public async Task<IReadOnlyList<StackDuplicateGroup>> GetGroupsAsync(string organizationId, string? projectId = null)
    {
        var groups = await GetGroupsFromCacheAsync(organizationId, projectId);
        var found = (await GetAssistantDuplicatesAsync(organizationId)).Where(p => projectId is null || String.Equals(p.Key, projectId, StringComparison.Ordinal)).SelectMany(p => p.Value).ToList();
        if (groups.Count == 0 && found.Count == 0)
            return [];

        // Someone may have merged, fixed or ignored some of them since.
        var ids = groups.SelectMany(g => g.Duplicates.Select(d => d.StackId).Append(g.StackId)).Concat(found.SelectMany(d => new[] { d.StackId, d.OtherStackId })).Distinct(StringComparer.Ordinal).ToList();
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

        AddAssistantDuplicates(results, found, stacks);
        return results;
    }

    /// <summary>A stack that's already in a group isn't added to another one. What Exie found for it shows once that group is decided.</summary>
    private static void AddAssistantDuplicates(List<StackDuplicateGroup> groups, IReadOnlyCollection<AssistantDuplicate> found, IReadOnlyDictionary<string, Stack> stacks)
    {
        var grouped = groups.SelectMany(g => g.Duplicates.Select(d => d.Stack).Append(g.Stack)).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var pair in found)
        {
            if (!stacks.TryGetValue(pair.StackId, out var stack) || !stacks.TryGetValue(pair.OtherStackId, out var other) || stack.IsNotDuplicateOf(other))
                continue;

            if (other.TotalOccurrences > stack.TotalOccurrences)
                (stack, other) = (other, stack);

            int index = groups.FindIndex(g => String.Equals(g.Stack.Id, stack.Id, StringComparison.Ordinal));
            if (grouped.Contains(other.Id) || index < 0 && grouped.Contains(stack.Id))
                continue;

            // A group is merged at once. Groups of the rules can fill the list, so they don't push out what Exie found.
            if (index < 0 ? groups.Count >= MaximumGroups + MaximumAssistantDuplicates : groups[index].Duplicates.Count >= StackMergeService.MaximumSources)
                continue;

            var duplicate = new StackDuplicate(other, 0, [pair.Reason]);
            if (index < 0)
                groups.Add(new StackDuplicateGroup(stack, [duplicate]));
            else
                groups[index] = groups[index] with { Duplicates = [.. groups[index].Duplicates, duplicate] };

            grouped.Add(stack.Id);
            grouped.Add(other.Id);
        }
    }

    /// <summary>The open error stacks that the rules found no duplicate for, with the most events first.</summary>
    public async Task<IReadOnlyList<Stack>> GetErrorStacksWithoutDuplicateAsync(string organizationId, string projectId)
    {
        var sinceUtc = _timeProvider.GetUtcNow().UtcDateTime.Subtract(_recent);
        var stacks = await _stackRepository.GetForComparisonAsync(organizationId, projectId, [Stack.KnownTypes.Error], sinceUtc, MaximumComparedStacks, statuses: _activeStatuses);
        var duplicateIds = FindGroups(stacks).SelectMany(g => g.Duplicates).Select(d => d.Stack.Id).ToHashSet(StringComparer.Ordinal);
        return stacks.Where(s => !duplicateIds.Contains(s.Id)).OrderByDescending(s => s.TotalOccurrences).ToList();
    }

    /// <summary>What Exie found, by project. Projects that turned this off since are left out, and come back when it's on again.</summary>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<AssistantDuplicate>>> GetAssistantDuplicatesAsync(string organizationId)
    {
        var found = await GetAllAssistantDuplicatesAsync(organizationId);
        if (found.Count == 0)
            return found;

        var projects = await _projectRepository.GetByIdsAsync(new Ids(found.Keys), o => o.Cache());
        return projects.Where(p => p.AssistantDuplicatesEnabled).ToDictionary(p => p.Id, p => found[p.Id], StringComparer.Ordinal);
    }

    /// <summary>Adds what Exie found. The caller holds a lock for the organization, because its projects are saved together.</summary>
    public async Task AddAssistantDuplicatesAsync(string organizationId, string projectId, IReadOnlyCollection<AssistantDuplicate> duplicates)
    {
        var projects = await GetAllAssistantDuplicatesAsync(organizationId);
        projects[projectId] = duplicates.Concat(projects.GetValueOrDefault(projectId) ?? []).DistinctBy(GetPair).Take(MaximumAssistantDuplicates).ToList();
        await _cache.SetAsync(GetAssistantCacheKey(organizationId), projects, _assistantExpiration);
    }

    private Task<Dictionary<string, IReadOnlyList<AssistantDuplicate>>> GetAllAssistantDuplicatesAsync(string organizationId)
        => _cache.GetAsync<Dictionary<string, IReadOnlyList<AssistantDuplicate>>>(GetAssistantCacheKey(organizationId), []);

    private static (string, string) GetPair(AssistantDuplicate duplicate)
        => String.CompareOrdinal(duplicate.StackId, duplicate.OtherStackId) < 0 ? (duplicate.StackId, duplicate.OtherStackId) : (duplicate.OtherStackId, duplicate.StackId);

    private static bool IsPairOf(AssistantDuplicate pair, Stack stack)
        => String.Equals(pair.StackId, stack.Id, StringComparison.Ordinal) || String.Equals(pair.OtherStackId, stack.Id, StringComparison.Ordinal);

    private static string GetOtherId(AssistantDuplicate pair, Stack stack)
        => String.Equals(pair.StackId, stack.Id, StringComparison.Ordinal) ? pair.OtherStackId : pair.StackId;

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

    internal static string GetAssistantCacheKey(string organizationId) => $"Organization:{organizationId}:assistant-duplicate-stacks";

    internal static string GetGroupsCacheKey(string organizationId, string? projectId)
        => projectId is null ? $"Organization:{organizationId}:duplicate-stacks" : $"Organization:{organizationId}:Project:{projectId}:duplicate-stacks";

    internal sealed record CachedGroup(string StackId, List<CachedDuplicate> Duplicates);

    internal sealed record CachedDuplicate(string StackId, double Score, IReadOnlyList<string> Reasons);
}
