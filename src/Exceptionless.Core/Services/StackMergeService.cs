using System.Text.RegularExpressions;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Stacking;
using Exceptionless.Core.Stacking.Rules;
using Exceptionless.DateTimeExtensions;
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

    /// <summary>The same, for a rule nobody asked for.</summary>
    internal const string LearnedRuleComment = "# Added for messages that only differ in a value, so new ones like them go to the same stack.";

    internal const string SeparateRuleComment = "# Added when a stack was separated, so its messages stay out of the rule below.";

    private static readonly TimeSpan _lockTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan _acquireTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Separating a stack this soon after it was merged takes back a mistake.</summary>
    private static readonly TimeSpan _undoPeriod = TimeSpan.FromHours(1);

    private readonly IStackRepository _stackRepository;
    private readonly IEventRepository _eventRepository;
    private readonly IProjectRepository _projectRepository;
    private readonly IQueue<WorkItemData> _workItemQueue;
    private readonly ILockProvider _lockProvider;
    private readonly TimeProvider _timeProvider;

    public StackMergeService(IStackRepository stackRepository, IEventRepository eventRepository, IProjectRepository projectRepository, IQueue<WorkItemData> workItemQueue, ILockProvider lockProvider, TimeProvider timeProvider)
    {
        _stackRepository = stackRepository;
        _eventRepository = eventRepository;
        _projectRepository = projectRepository;
        _workItemQueue = workItemQueue;
        _lockProvider = lockProvider;
        _timeProvider = timeProvider;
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
    /// <param name="canMerge">
    /// For merges nobody asked for: whether a target and a source can still be merged. Someone may have decided about them
    /// while the merge waited for its turn.
    /// </param>
    /// <returns>Why the stacks can't be merged, or null when they were.</returns>
    public async Task<string?> MergeAsync(string projectId, string targetStackId, IReadOnlyCollection<string> sourceStackIds, string? messagePattern = null, Func<Stack, Stack, bool>? canMerge = null)
    {
        string[] sourceIds = sourceStackIds.Where(id => !String.Equals(id, targetStackId, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).ToArray();
        if (sourceIds.Length == 0)
            return "Choose at least two stacks to merge.";

        if (sourceIds.Length > MaximumSources)
            return $"Merge at most {MaximumSources} stacks at a time.";

        await using var mergeLock = await _lockProvider.TryAcquireAsync(GetLockKey(projectId), _lockTimeout, _acquireTimeout);
        if (mergeLock is null)
            return "Other stacks of this project are being merged. Try again in a moment.";

        // Repeating a merge that failed halfway finishes it.
        var stacks = await _stackRepository.GetByIdsAsync([targetStackId, .. sourceIds], o => o.Cache(false).IncludeSoftDeletes());
        var target = stacks.FirstOrDefault(s => String.Equals(s.Id, targetStackId, StringComparison.Ordinal));
        var sources = stacks.Where(s => !ReferenceEquals(s, target)).ToList();
        if (target is null || target.IsDeleted || sources.Count != sourceIds.Length || sources.Any(s => s.IsDeleted && !String.Equals(s.MergedIntoStackId, targetStackId, StringComparison.Ordinal)))
            return "One of the stacks no longer exists.";

        if (stacks.Any(s => !String.Equals(s.ProjectId, projectId, StringComparison.Ordinal)))
            return "Only stacks of the same project can be merged.";

        if (sources.Any(s => !String.Equals(s.Type, target.Type, StringComparison.OrdinalIgnoreCase)))
            return "Only stacks of the same type can be merged.";

        if (canMerge is not null && !sources.All(s => canMerge(target, s)))
            return "Someone decided about one of the stacks.";

        if (stacks.Sum(s => s.GetSignatures().Count()) > MaximumSignatures)
            return "These stacks hold too many kinds of events to merge. Use a stacking rule instead.";

        GroupRule? rule = null;
        if (!String.IsNullOrWhiteSpace(messagePattern))
        {
            var project = await _projectRepository.GetByIdAsync(projectId, o => o.Cache(false));
            if (project is null)
                return "The project no longer exists.";

            (string? error, rule) = await GetGroupRuleAsync(project, target, stacks, messagePattern.Trim());
            if (error is not null)
                return error;
        }

        var unmerged = sources.Where(s => !s.IsDeleted).ToList();
        if (unmerged.Count > 0)
        {
            var alreadyMerged = await _stackRepository.GetMergedStacksAsync(projectId, unmerged.Select(s => s.Id).ToList());
            await _stackRepository.MergeAsync(target, unmerged, alreadyMerged);
        }

        // The stack knows the rule's signature before events can have it.
        if (rule is not null && await _stackRepository.AddSignatureAliasAsync(target, rule.SignatureHash))
        {
            if (rule.Line is not null)
                await AddRuleAsync(projectId, canMerge is null ? RuleComment : LearnedRuleComment, rule.Line);

            if (IsLog(target))
                await _stackRepository.SetMessagePatternAsync(target, messagePattern!.Trim());
        }

        await _workItemQueue.EnqueueAsync(new MoveStackEventsWorkItem
        {
            OrganizationId = target.OrganizationId,
            ProjectId = target.ProjectId,
            StackIds = sourceIds,
            TargetStackId = target.Id
        });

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
        // The ones it went along with still have its signatures, and would take its events when they come back.
        var mergedThrough = mergedStacks.Where(s => !ReferenceEquals(s, merged) && s.HasSignature(merged.SignatureHash)).ToList();
        var mergedUtc = merged.MergedUtc;
        var remaining = mergedStacks.Except([merged, .. mergedBefore]).ToList();
        await StopGroupingAsync(target, merged, remaining, isUndo: mergedUtc?.Add(_undoPeriod).IsAfter(_timeProvider.GetUtcNow().UtcDateTime) is true);
        var (firstOccurrenceUtc, lastOccurrenceUtc) = await _eventRepository.GetOccurrenceDatesAsync(target, merged.GetSignatures().ToList());
        await _stackRepository.SeparateAsync(target, merged, mergedBefore, mergedThrough, firstOccurrenceUtc, lastOccurrenceUtc);

        // With only one kind of message left, the stack is named after it again.
        if (target.SignatureInfo.GetString("Message") is { Length: > 0 } message)
        {
            var pattern = new Glob(message, ignoreCase: true);
            if (!remaining.Any(s => pattern.IsMatch(s.Title)))
                await _stackRepository.RestoreMessageAsync(target);
        }

        await _workItemQueue.EnqueueAsync(new MoveStackEventsWorkItem
        {
            OrganizationId = merged.OrganizationId,
            ProjectId = merged.ProjectId,
            StackIds = [merged.Id],
            TargetStackId = target.Id,
            SeparatedFromMergeUtc = mergedUtc
        });

        return null;
    }

    /// <summary>The rule that puts messages like the pattern in the target: a new one, or the one that already does.</summary>
    private async Task<(string? Error, GroupRule? Rule)> GetGroupRuleAsync(Project project, Stack target, IReadOnlyCollection<Stack> stacks, string messagePattern)
    {
        string? matcher = GetMatcher(stacks, messagePattern);
        if (matcher is null)
            return ("Only errors of the same type can be grouped by their message.", null);

        var words = WordRegex().Matches(messagePattern).Select(m => m.Value.ToLowerInvariant()).ToList();
        if (words.Count < 2)
            return ("The message pattern needs at least two words that are always the same.", null);

        string? problem = StackingRuleParser.TryParseLine($"{matcher} -> group merge", out var messageRule);
        if (problem is null && stacks.Any(s => messageRule!.MatchMessage(s.Title) is null))
            return ("The message pattern doesn't match every stack.", null);

        var projectRules = ProjectStackingRules.Get(project.StackingRules).Rules;
        var existing = projectRules.FirstOrDefault(r => r.Action == StackingRuleAction.Group && r.Text.Contains($"message:{StackingRuleParser.Quote(messagePattern)} -> ", StringComparison.Ordinal) && stacks.All(s => MatchesStack(r, s)));
        if (existing is not null)
        {
            string signatureHash = StackingEngine.GetGroupSignatureHash(target.Type, existing.Argument!);
            return await IsOwnedByAnotherStackAsync(project.Id, stacks, signatureHash)
                ? ("Messages like these already go to another stack. Merge these stacks into that one, or merge them without grouping new messages.", null)
                : (null, new GroupRule(null, signatureHash));
        }

        string key = await GetUniqueKeyAsync(project, target, words);
        string line = $"{matcher} -> group {key}";
        problem ??= GetNewError(project.StackingRules, AddRule(project.StackingRules, RuleComment, line));
        return problem is null
            ? (null, new GroupRule(line, StackingEngine.GetGroupSignatureHash(target.Type, key)))
            : ($"Can't group by this message pattern: {problem}", null);
    }

    /// <summary>
    /// A name for a rule of the stack that no other rule has. The stack of a rule that was removed still has its signature, so
    /// its name isn't used for another stack either.
    /// </summary>
    private async Task<string> GetUniqueKeyAsync(Project project, Stack owner, IEnumerable<string> words)
    {
        var usedKeys = ProjectStackingRules.Get(project.StackingRules).Rules.Select(r => r.Argument).OfType<string>().ToHashSet(StringComparer.Ordinal);
        string key = String.Join('-', words);
        if (key.Length > MaximumKeyLength)
            key = key[..MaximumKeyLength].Trim('-');

        string uniqueKey = key;
        for (int number = 2; usedKeys.Contains(uniqueKey) || await IsOwnedByAnotherStackAsync(project.Id, [owner], StackingEngine.GetGroupSignatureHash(owner.Type, uniqueKey)); number++)
            uniqueKey = $"{key}-{number}";

        return uniqueKey;
    }

    private async Task<bool> IsOwnedByAnotherStackAsync(string projectId, IReadOnlyCollection<Stack> stacks, string signatureHash)
        => !stacks.Any(s => s.HasSignature(signatureHash)) && (await _stackRepository.GetExistingSignatureHashesAsync(projectId, [signatureHash])).Count > 0;

    /// <summary>What a rule for these messages of the stacks has before its arrow. Null when their errors aren't of one type.</summary>
    private static string? GetMatcher(IReadOnlyCollection<Stack> stacks, string messagePattern)
    {
        string matcher = $"message:{StackingRuleParser.Quote(messagePattern)}";
        if (stacks.Any(s => String.Equals(s.Type, Stack.KnownTypes.Error, StringComparison.OrdinalIgnoreCase)))
        {
            var types = stacks.Select(s => s.SignatureInfo.GetString("ExceptionType")).Distinct(StringComparer.Ordinal).ToList();
            return types is [{ Length: > 0 } type] ? $"type:{StackingRuleParser.Quote(type)} {matcher}" : null;
        }

        // Another source can log the same words about something else, and an error with the words of these messages is news.
        if (stacks.All(IsLog))
        {
            // Only a signature with the message says that the messages had no level or source.
            bool hasMessage = stacks.All(s => s.SignatureInfo.ContainsKey("Message"));
            var levels = stacks.Select(s => s.SignatureInfo.GetString("Level")).Distinct(StringComparer.Ordinal).ToList();
            if (levels is [{ } level] && (level.Length > 0 || hasMessage))
                matcher = $"level:{StackingRuleParser.Quote(level)} {matcher}";

            var sources = stacks.Select(s => s.SignatureInfo.GetString("Source")).Distinct(StringComparer.Ordinal).ToList();
            if (sources is [{ } source] && (source.Length > 0 || hasMessage))
                matcher = $"source:{StackingRuleParser.Quote(source)} {matcher}";
        }

        return matcher;
    }

    private async Task AddRuleAsync(string projectId, string comment, string line)
    {
        // Merging takes a while, and someone may have changed the rules meanwhile.
        if (await _projectRepository.GetByIdAsync(projectId, o => o.Cache(false)) is { } project)
            await _projectRepository.SetStackingSettingsAsync(project, AddRule(project.StackingRules, comment, line), rememberPrevious: false);
    }

    private static string AddRule(string? rules, string comment, string line) => $"{rules?.TrimEnd()}\n{comment}\n{line}".TrimStart();

    /// <summary>The problem that a change to the rules adds. They can have invalid lines already.</summary>
    private static string? GetNewError(string? rules, string changedRules)
    {
        ProjectStackingRules.Parse(rules, out var errors);
        ProjectStackingRules.Parse(changedRules, out var changedErrors);
        return changedErrors.Count > errors.Count ? changedErrors[^1] : null;
    }

    /// <summary>
    /// Keeps future messages of a stack that's separated out of the target. While a rule groups other merged stacks too, or when
    /// someone wrote it, it stays, and the separated stack gets a rule of its own above it. Otherwise the rule goes.
    /// </summary>
    private async Task StopGroupingAsync(Stack target, Stack merged, IReadOnlyCollection<Stack> remaining, bool isUndo)
    {
        var project = await _projectRepository.GetByIdAsync(target.ProjectId, o => o.Cache(false));
        if (String.IsNullOrWhiteSpace(project?.StackingRules))
            return;

        string[] lines = project.StackingRules.Split('\n');
        var changed = new List<string>(lines.Length + 2);
        bool hasOwnRule = false;
        bool removedRule = false;
        foreach (string line in lines)
        {
            if (StackingRuleParser.TryParseLine(line, out var rule) is not null || rule is not { Action: StackingRuleAction.Group, Message.Count: > 0 } || !MatchesTitle(rule, merged))
            {
                changed.Add(line);
                continue;
            }

            // The separated stack takes its own rules along, and rules of other stacks don't matter here.
            string signatureHash = StackingEngine.GetGroupSignatureHash(target.Type, rule.Argument!);
            if (merged.HasSignature(signatureHash) || !target.HasSignature(signatureHash))
            {
                hasOwnRule |= merged.HasSignature(signatureHash);
                changed.Add(line);
                continue;
            }

            bool isMergeRule = changed.Count > 0 && changed[^1].Trim() is RuleComment or LearnedRuleComment;
            if (!isMergeRule || remaining.Any(s => MatchesTitle(rule, s)))
            {
                // Until the stack is back, its messages keep going to the target.
                var separateRule = hasOwnRule ? null : await GetSeparateRuleAsync(project, target, merged, remaining);
                if (separateRule is not null && await _stackRepository.AddSignatureAliasAsync(merged, separateRule.SignatureHash, target.Id))
                {
                    changed.InsertRange(isMergeRule ? changed.Count - 1 : changed.Count, [SeparateRuleComment, separateRule.Line!]);
                    hasOwnRule = true;
                }

                if (hasOwnRule || !isMergeRule)
                {
                    changed.Add(line);
                    continue;
                }
            }

            changed.RemoveAt(changed.Count - 1);
            removedRule = true;

            // The rules that made exceptions to this one have nothing to do anymore.
            while (changed.Count > 1 && String.Equals(changed[^2].Trim(), SeparateRuleComment, StringComparison.Ordinal))
                changed.RemoveRange(changed.Count - 2, 2);
        }

        // Without the rule, messages that only it sent to the target start stacks of their own. They find the target's status with the
        // old settings. An undo right after the merge has hardly any of those.
        string rules = String.Join('\n', changed);
        if (!String.Equals(rules, project.StackingRules, StringComparison.Ordinal))
            await _projectRepository.SetStackingSettingsAsync(project, rules, rememberPrevious: removedRule && !isUndo);
    }

    /// <summary>A rule for only the messages of a stack that's separated. Null when it can't tell them from the others.</summary>
    private async Task<GroupRule?> GetSeparateRuleAsync(Project project, Stack target, Stack merged, IReadOnlyCollection<Stack> remaining)
    {
        // A signature's message has placeholders where the stack's messages vary: "Order <number> shipped".
        string message = merged.SignatureInfo.GetString("Message") is { Length: > 0 } signatureMessage
            ? LogMessageTemplate.PlaceholderRegex().Replace(signatureMessage, "*")
            : merged.Title;
        if (message.Length > StackingRuleParser.MaximumValueLength)
            message = String.Concat(message.AsSpan(0, StackingRuleParser.MaximumValueLength - 1), "*");

        if (GetMatcher([merged], message) is not { } matcher)
            return null;

        string key = await GetUniqueKeyAsync(project, merged, WordRegex().Matches(message).Select(m => m.Value.ToLowerInvariant()));
        string line = $"{matcher} -> group {key}";
        string? problem = StackingRuleParser.TryParseLine(line, out var rule) ?? GetNewError(project.StackingRules, $"{line}\n{SeparateRuleComment}\n{project.StackingRules}");
        if (problem is not null || rule!.MatchMessage(merged.Title) is null)
            return null;

        // A stack that's named after a pattern still gets the messages it's named after without one.
        return remaining.Append(target).Any(s => MatchesTitle(rule, s) || rule.MatchesLevel(GetLevel(s)) && s.SignatureInfo.GetString(Stack.KnownSignatureInfoKeys.TitleBeforeMerge) is { Length: > 0 } title && rule.MatchMessage(title) is not null)
            ? null
            : new GroupRule(line, StackingEngine.GetGroupSignatureHash(merged.Type, key));
    }

    private static bool MatchesTitle(StackingRule rule, Stack stack) => rule.MatchesLevel(GetLevel(stack)) && rule.MatchMessage(stack.Title) is not null;

    private static bool MatchesStack(StackingRule rule, Stack stack)
        => MatchesTitle(rule, stack) && rule.MatchesType(stack.SignatureInfo.GetString("ExceptionType")) && (rule.Source is null || rule.Source.IsMatch(stack.SignatureInfo.GetString("Source")));

    private static string? GetLevel(Stack stack) => stack.SignatureInfo.GetString("Level") is { Length: > 0 } level ? level : null;

    private static bool IsLog(Stack stack) => String.Equals(stack.Type, Stack.KnownTypes.Log, StringComparison.OrdinalIgnoreCase);

    /// <param name="Line">The line to add to the project's rules. Null when they already have the rule.</param>
    /// <param name="SignatureHash">The signature of the events the rule matches.</param>
    private sealed record GroupRule(string? Line, string SignatureHash);

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex WordRegex();

    internal static string GetLockKey(string projectId) => String.Concat("Project:", projectId, ":merge-stacks");
}
