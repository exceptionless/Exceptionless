using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Exceptionless.Core.Stacking;
using Exceptionless.Core.Stacking.Rules;
using Exceptionless.DateTimeExtensions;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Lock;
using Foundatio.Repositories;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Jobs.WorkItemHandlers;

/// <summary>
/// Puts log messages that only differ in a name or another value in one stack, and adds the stacking rule that keeps future
/// ones there. People can separate the stacks again, and the rule is one of the project's own rules.
/// </summary>
public sealed class LearnLogMessagesWorkItemHandler : WorkItemHandlerBase
{
    /// <summary>Leaves room for the project's own rules.</summary>
    internal const int MaximumRules = ProjectStackingRules.MaximumRules / 2;

    /// <summary>When a work item is lost, the next source that starts many stacks queues another one.</summary>
    internal static readonly TimeSpan QueuedExpiration = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan _recent = TimeSpan.FromDays(30);

    /// <summary>
    /// Messages often arrive in bursts. New stacks can't be searched right away, and events that were being processed when a
    /// rule was added still start stacks without it.
    /// </summary>
    private static readonly TimeSpan _settleTime = TimeSpan.FromSeconds(5);
    private readonly IProjectRepository _projectRepository;
    private readonly IStackRepository _stackRepository;
    private readonly StackMergeService _stackMergeService;
    private readonly ILockProvider _lockProvider;
    private readonly ICacheClient _cache;
    private readonly TimeProvider _timeProvider;

    public LearnLogMessagesWorkItemHandler(IProjectRepository projectRepository, IStackRepository stackRepository, StackMergeService stackMergeService, ILockProvider lockProvider, ICacheClient cache, TimeProvider timeProvider, ILoggerFactory loggerFactory) : base(loggerFactory)
    {
        _projectRepository = projectRepository;
        _stackRepository = stackRepository;
        _stackMergeService = stackMergeService;
        _lockProvider = lockProvider;
        _cache = cache;
        _timeProvider = timeProvider;
    }

    public override Task<ILock?> GetWorkItemLockAsync(object workItem, CancellationToken cancellationToken = default)
        => _lockProvider.TryAcquireAsync(GetLockKey(((LearnLogMessagesWorkItem)workItem).ProjectId), TimeSpan.FromMinutes(10), cancellationToken);

    public override async Task HandleItemAsync(WorkItemContext context)
    {
        var wi = context.GetData<LearnLogMessagesWorkItem>()!;
        using var _ = Log.BeginScope(new ExceptionlessState().Organization(wi.OrganizationId).Project(wi.ProjectId));

        // Before the delay, so stacks that start from now on queue another work item when this one could miss them.
        await _cache.RemoveAsync(GetQueuedCacheKey(wi.ProjectId));
        await Task.Delay(_settleTime, _timeProvider, context.CancellationToken);

        // An error is another problem than a warning with the same words.
        var learned = new List<(string TargetId, (string Source, string? Level) Origin, Glob Pattern)>();
        var templates = (await GetStacksAsync(wi)).GroupBy(GetOrigin).SelectMany(LogMessageTemplate.Find).ToList();
        if (templates.Count == 0)
            return;

        // However long ago it was: a rule would send the messages someone discarded to another stack.
        var decided = await _stackRepository.GetDecidedLogStacksAsync(wi.ProjectId);
        foreach (var template in templates)
        {
            var pattern = new Glob(template.Pattern, ignoreCase: true);
            var origin = GetOrigin(template.Stacks[0]);
            if (decided.Any(s => GetOrigin(s).Equals(origin) && pattern.IsMatch(s.Title)))
                continue;

            var project = await _projectRepository.GetByIdAsync(wi.ProjectId, o => o.Cache(false));
            if (project is null || ProjectStackingRules.Get(project.StackingRules).Rules.Count >= MaximumRules)
                break;

            if (IsTurnedOff(project.StackingRules, origin.Source, origin.Level, template.Pattern))
                continue;

            var target = template.Stacks.MaxBy(s => s.TotalOccurrences)!;
            if (await MergeAsync(wi.ProjectId, target.Id, template.Stacks, template.Pattern))
                learned.Add((target.Id, origin, pattern));
        }

        if (learned.Count == 0)
            return;

        await Task.Delay(_settleTime, _timeProvider, context.CancellationToken);
        var remaining = (await GetStacksAsync(wi)).Where(s => !IsDecided(s)).ToList();
        foreach (var (targetId, origin, pattern) in learned)
            await MergeAsync(wi.ProjectId, targetId, remaining.Where(s => GetOrigin(s).Equals(origin) && pattern.IsMatch(s.Title)));
    }

    private async Task<IEnumerable<Stack>> GetStacksAsync(LearnLogMessagesWorkItem wi)
    {
        var sinceUtc = _timeProvider.GetUtcNow().UtcDateTime.Subtract(_recent);
        var stacks = await _stackRepository.GetForComparisonAsync(wi.OrganizationId, wi.ProjectId, [Stack.KnownTypes.Log], sinceUtc, StackDuplicateService.MaximumComparedStacks);

        // A rule already says where these messages go.
        return stacks.Where(s => !s.SignatureInfo.ContainsKey("Rule"));
    }

    private static (string Source, string? Level) GetOrigin(Stack stack)
        => (stack.SignatureInfo.GetString("Source") ?? String.Empty, stack.SignatureInfo.TryGetValue("Level", out string? level) ? level : null);

    /// <summary>Whether someone turned the rule into a comment to stop it.</summary>
    private static bool IsTurnedOff(string? rules, string source, string? level, string pattern)
    {
        string matcher = $"message:{StackingRuleParser.Quote(pattern)} -> ";
        return rules?.Split('\n').Any(line => line.TrimStart().StartsWith('#') && line.Contains(matcher, StringComparison.Ordinal)
            && StackingRuleParser.TryParseLine(line.Trim().TrimStart('#').Trim(), out var rule) is null
            && rule!.MatchesLevel(level) && (rule.Source is null || rule.Source.IsMatch(source))) is true;
    }

    /// <summary>When someone decided something about one of the messages, they see them as different.</summary>
    private static bool IsDecided(Stack stack)
        => stack.Status is not StackStatus.Open || stack.OccurrencesAreCritical || stack.NotDuplicateStackIds is { Count: > 0 };

    private async Task<bool> MergeAsync(string projectId, string targetId, IEnumerable<Stack> stacks, string? messagePattern = null)
    {
        foreach (string[] sourceIds in stacks.Select(s => s.Id).Where(id => !String.Equals(id, targetId, StringComparison.Ordinal)).Chunk(StackMergeService.MaximumSources))
        {
            string? error = await _stackMergeService.MergeAsync(projectId, targetId, sourceIds, messagePattern, (target, source) => !IsDecided(target) && !IsDecided(source));
            if (error is not null)
            {
                Log.LogInformation("Did not put {StackCount} log stacks in {StackId}: {Reason}", sourceIds.Length, targetId, error);
                return false;
            }

            // The first merge adds the rule.
            messagePattern = null;
            Log.LogInformation("Put {StackCount} log stacks that only differ in a value in {StackId}", sourceIds.Length, targetId);
        }

        return true;
    }

    internal static string GetQueuedCacheKey(string projectId) => String.Concat("Project:", projectId, ":learn-log-messages-queued");

    internal static string GetLockKey(string projectId) => String.Concat("Project:", projectId, ":learn-log-messages");
}
