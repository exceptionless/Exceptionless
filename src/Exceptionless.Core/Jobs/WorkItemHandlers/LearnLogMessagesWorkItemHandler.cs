using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Exceptionless.Core.Stacking;
using Exceptionless.Core.Stacking.Rules;
using Exceptionless.DateTimeExtensions;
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

    private const int MaximumDecidedStacks = 5000;
    private static readonly IReadOnlyCollection<StackStatus> _decidedStatuses = Enum.GetValues<StackStatus>().Where(s => s is not StackStatus.Open).ToList();

    private static readonly TimeSpan _recent = TimeSpan.FromDays(30);

    /// <summary>Events that were being processed when a rule was added still start stacks without it.</summary>
    private static readonly TimeSpan _settleTime = TimeSpan.FromSeconds(5);
    private readonly IProjectRepository _projectRepository;
    private readonly IStackRepository _stackRepository;
    private readonly StackMergeService _stackMergeService;
    private readonly ILockProvider _lockProvider;
    private readonly TimeProvider _timeProvider;

    public LearnLogMessagesWorkItemHandler(IProjectRepository projectRepository, IStackRepository stackRepository, StackMergeService stackMergeService, ILockProvider lockProvider, TimeProvider timeProvider, ILoggerFactory loggerFactory) : base(loggerFactory)
    {
        _projectRepository = projectRepository;
        _stackRepository = stackRepository;
        _stackMergeService = stackMergeService;
        _lockProvider = lockProvider;
        _timeProvider = timeProvider;
    }

    public override Task<ILock?> GetWorkItemLockAsync(object workItem, CancellationToken cancellationToken = default)
        => _lockProvider.TryAcquireAsync(GetLockKey(((LearnLogMessagesWorkItem)workItem).ProjectId), TimeSpan.FromMinutes(10), cancellationToken);

    public override async Task HandleItemAsync(WorkItemContext context)
    {
        var wi = context.GetData<LearnLogMessagesWorkItem>()!;
        using var _ = Log.BeginScope(new ExceptionlessState().Organization(wi.OrganizationId).Project(wi.ProjectId));

        var learned = new Dictionary<string, string>(StringComparer.Ordinal);
        var stacks = (await GetStacksAsync(wi)).ToList();
        var templates = LogMessageTemplate.Find(stacks);
        if (templates.Count == 0)
            return;

        // However long ago it was: a rule would send the messages someone discarded to another stack.
        var decided = (await GetDecidedStacksAsync(wi)).Concat(stacks.Where(IsDecided)).ToList();
        foreach (var template in templates)
        {
            var pattern = new Glob(template.Pattern, ignoreCase: true);
            if (decided.Any(s => pattern.IsMatch(s.Title)))
                continue;

            // A rule can't tell an error from a warning with the same words.
            if (template.Stacks.Select(s => s.SignatureInfo.GetString("Level")).Distinct(StringComparer.Ordinal).Count() > 1)
                continue;

            var project = await _projectRepository.GetByIdAsync(wi.ProjectId, o => o.Cache(false));
            if (project is null || ProjectStackingRules.Get(project.StackingRules).Rules.Count >= MaximumRules)
                break;

            // Someone turned the rule into a comment to stop it.
            if (project.StackingRules?.Contains(StackingRuleParser.Quote(template.Pattern), StringComparison.Ordinal) is true)
                continue;

            var target = template.Stacks.MaxBy(s => s.TotalOccurrences)!;
            if (await MergeAsync(wi.ProjectId, target.Id, template.Stacks, template.Pattern))
                learned[target.Id] = template.Pattern;
        }

        if (learned.Count == 0)
            return;

        await Task.Delay(_settleTime, _timeProvider, context.CancellationToken);
        var remaining = (await GetStacksAsync(wi)).Where(s => !IsDecided(s)).ToList();
        foreach (var (targetId, pattern) in learned)
        {
            var glob = new Glob(pattern, ignoreCase: true);
            await MergeAsync(wi.ProjectId, targetId, remaining.Where(s => glob.IsMatch(s.Title)));
        }
    }

    private async Task<IEnumerable<Stack>> GetStacksAsync(LearnLogMessagesWorkItem wi)
    {
        var sinceUtc = _timeProvider.GetUtcNow().UtcDateTime.Subtract(_recent);
        return FromSource(wi, await _stackRepository.GetForComparisonAsync(wi.OrganizationId, wi.ProjectId, [Stack.KnownTypes.Log], sinceUtc, StackDuplicateService.MaximumComparedStacks));
    }

    private async Task<IEnumerable<Stack>> GetDecidedStacksAsync(LearnLogMessagesWorkItem wi)
        => FromSource(wi, await _stackRepository.GetForComparisonAsync(wi.OrganizationId, wi.ProjectId, [Stack.KnownTypes.Log], null, MaximumDecidedStacks, statuses: _decidedStatuses));

    private static IEnumerable<Stack> FromSource(LearnLogMessagesWorkItem wi, IReadOnlyCollection<Stack> stacks)
        => stacks.Where(s => String.Equals(s.SignatureInfo.GetString("Source"), wi.Source?.Trim(), StringComparison.Ordinal));

    /// <summary>When someone decided something about one of the messages, they see them as different.</summary>
    private static bool IsDecided(Stack stack)
        => stack.Status is not StackStatus.Open || stack.OccurrencesAreCritical || stack.NotDuplicateStackIds is { Count: > 0 };

    private async Task<bool> MergeAsync(string projectId, string targetId, IEnumerable<Stack> stacks, string? messagePattern = null)
    {
        foreach (string[] sourceIds in stacks.Select(s => s.Id).Where(id => !String.Equals(id, targetId, StringComparison.Ordinal)).Chunk(StackMergeService.MaximumSources))
        {
            string? error = await _stackMergeService.MergeAsync(projectId, targetId, sourceIds, messagePattern);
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

    internal static string GetLockKey(string projectId) => String.Concat("Project:", projectId, ":learn-log-messages");
}
