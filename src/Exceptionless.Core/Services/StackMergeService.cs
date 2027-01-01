using System.Text.RegularExpressions;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Stacking;
using Exceptionless.Core.Stacking.Rules;
using Foundatio.Jobs;
using Foundatio.Lock;
using Foundatio.Queues;
using Foundatio.Repositories;

namespace Exceptionless.Core.Services;

/// <summary>
/// Merges stacks that are the same problem, and separates them again. The merge is remembered: future events of every merged
/// stack go to the one that was kept. Callers have already verified that the actor may access the stacks.
/// </summary>
public sealed partial class StackMergeService
{
    /// <summary>How many stacks one request can merge into another.</summary>
    public const int MaximumSources = 50;

    /// <summary>How many signatures a stack can have. They're part of the stack, so every read of it loads them.</summary>
    public const int MaximumSignatures = 500;

    /// <summary>Of the name a rule gives the stack.</summary>
    private const int MaximumKeyLength = 40;

    /// <summary>Says where the rule came from, since the project's rules can hold ones nobody there wrote.</summary>
    internal const string RuleComment = "# Added when stacks were merged, so new messages like theirs go to the same stack.";

    private static readonly TimeSpan _lockTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan _acquireTimeout = TimeSpan.FromSeconds(30);

    private readonly IStackRepository _stackRepository;
    private readonly IEventRepository _eventRepository;
    private readonly IProjectRepository _projectRepository;
    private readonly IQueue<WorkItemData> _workItemQueue;
    private readonly ILockProvider _lockProvider;

    public StackMergeService(IStackRepository stackRepository, IEventRepository eventRepository, IProjectRepository projectRepository, IQueue<WorkItemData> workItemQueue, ILockProvider lockProvider)
    {
        _stackRepository = stackRepository;
        _eventRepository = eventRepository;
        _projectRepository = projectRepository;
        _workItemQueue = workItemQueue;
        _lockProvider = lockProvider;
    }

    /// <summary>
    /// Merges the sources into the target, which keeps its title, status and link. Their events move in the background.
    /// </summary>
    /// <param name="projectId">The project of the stacks.</param>
    /// <param name="targetStackId">The stack to keep.</param>
    /// <param name="sourceStackIds">The stacks to merge into it.</param>
    /// <param name="messagePattern">
    /// The message the stacks have in common, with <c>*</c> where it varies ("User * signed in"). When set, a stacking rule
    /// puts future messages like it in the target too, instead of a new stack for every one that wasn't merged.
    /// </param>
    /// <returns>Why the stacks can't be merged, or null when they were.</returns>
    public async Task<string?> MergeAsync(string projectId, string targetStackId, IReadOnlyCollection<string> sourceStackIds, string? messagePattern = null)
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

        GroupRule? rule = null;
        if (!String.IsNullOrWhiteSpace(messagePattern))
        {
            var project = await _projectRepository.GetByIdAsync(projectId, o => o.Cache(false));
            if (project is null)
                return "The project no longer exists.";

            string? error = TryCreateGroupRule(project, target, stacks, messagePattern.Trim(), out rule);
            if (error is not null)
                return error;
        }

        var alreadyMerged = await _stackRepository.GetMergedStacksAsync(projectId, sources.Select(s => s.Id).ToList());
        await _stackRepository.MergeAsync(target, sources, alreadyMerged);

        // The stack knows the rule's signature before events can have it.
        if (rule is not null && await _stackRepository.AddSignatureAliasAsync(target, rule.SignatureHash))
        {
            await _projectRepository.SetStackingSettingsAsync(rule.Project, rule.Rules);
            if (IsLog(target))
                await _stackRepository.SetMessagePatternAsync(target, messagePattern!.Trim());
        }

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
        await RemoveGroupRulesAsync(target, merged);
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

    private static string? TryCreateGroupRule(Project project, Stack target, IReadOnlyCollection<Stack> stacks, string messagePattern, out GroupRule? rule)
    {
        rule = null;
        string matcher = $"message:{StackingRuleParser.Quote(messagePattern)}";
        if (String.Equals(target.Type, Stack.KnownTypes.Error, StringComparison.OrdinalIgnoreCase))
        {
            if (!target.SignatureInfo.TryGetValue("ExceptionType", out string? type) || stacks.Any(s => !s.SignatureInfo.TryGetValue("ExceptionType", out string? other) || !String.Equals(type, other, StringComparison.Ordinal)))
                return "Only errors of the same type can be grouped by their message.";

            matcher = $"type:{StackingRuleParser.Quote(type)} {matcher}";
        }

        // Another source can log the same words about something else.
        if (IsLog(target))
        {
            var sources = stacks.Select(s => s.SignatureInfo.GetString("Source")).Distinct(StringComparer.Ordinal).ToList();
            if (sources is [{ Length: > 0 } source])
                matcher = $"source:{StackingRuleParser.Quote(source)} {matcher}";
        }

        var words = WordRegex().Matches(messagePattern).Select(m => m.Value.ToLowerInvariant()).ToList();
        if (words.Count < 2)
            return "The message pattern needs at least two words that are always the same.";

        var projectRules = ProjectStackingRules.Get(project.StackingRules);
        string key = String.Join('-', words).Truncate(MaximumKeyLength).Trim('-');
        string uniqueKey = key;
        for (int number = 2; projectRules.Rules.Any(r => String.Equals(r.Argument, uniqueKey, StringComparison.Ordinal)); number++)
            uniqueKey = $"{key}-{number}";

        string line = $"{matcher} -> group {uniqueKey}";
        string rules = $"{project.StackingRules?.TrimEnd()}\n{RuleComment}\n{line}".TrimStart();
        ProjectStackingRules.Parse(rules, out var errors);
        string? problem = StackingRuleParser.TryParseLine(line, out var parsed) ?? errors.LastOrDefault();
        if (problem is not null || parsed is null)
            return $"Can't group by this message pattern: {problem}";

        if (stacks.Any(s => parsed.MatchMessage(s.Title) is null))
            return "The message pattern doesn't match every stack.";

        rule = new GroupRule(project, rules, StackingEngine.GetGroupSignatureHash(target.Type, uniqueKey));
        return null;
    }

    /// <summary>Future messages of a stack that's separated don't belong to the target anymore, so the rules that send them there go.</summary>
    private async Task RemoveGroupRulesAsync(Stack target, Stack merged)
    {
        var project = await _projectRepository.GetByIdAsync(target.ProjectId, o => o.Cache(false));
        if (String.IsNullOrWhiteSpace(project?.StackingRules))
            return;

        string[] lines = project.StackingRules.Split('\n');
        var remaining = new List<string>(lines.Length);
        foreach (string line in lines)
        {
            if (StackingRuleParser.TryParseLine(line, out var rule) is not null || rule is not { Action: StackingRuleAction.Group, Message.Count: > 0 }
                || !target.HasSignature(StackingEngine.GetGroupSignatureHash(target.Type, rule.Argument!)) || rule.MatchMessage(merged.Title) is null)
                remaining.Add(line);
            else if (remaining.Count > 0 && String.Equals(remaining[^1].Trim(), RuleComment, StringComparison.Ordinal))
                remaining.RemoveAt(remaining.Count - 1);
        }

        if (remaining.Count < lines.Length)
            await _projectRepository.SetStackingSettingsAsync(project, String.Join('\n', remaining));
    }

    private static bool IsLog(Stack stack) => String.Equals(stack.Type, Stack.KnownTypes.Log, StringComparison.OrdinalIgnoreCase);

    private sealed record GroupRule(Project Project, string Rules, string SignatureHash);

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex WordRegex();

    internal static string GetLockKey(string projectId) => String.Concat("Project:", projectId, ":merge-stacks");
}
