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

    private static readonly TimeSpan _recent = TimeSpan.FromDays(30);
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

        var sinceUtc = _timeProvider.GetUtcNow().UtcDateTime.Subtract(_recent);
        var recentStacks = await _stackRepository.GetRecentForComparisonAsync(wi.OrganizationId, wi.ProjectId, Stack.KnownTypes.Log, sinceUtc, StackDuplicateService.MaximumComparedStacks);
        var stacks = recentStacks.Where(s => String.Equals(s.SignatureInfo.GetString("Source"), wi.Source?.Trim(), StringComparison.Ordinal));

        foreach (var template in LogMessageTemplate.Find(stacks))
        {
            // When someone decided something about one of the messages, they see them as different.
            if (template.Stacks.Any(s => s.Status is not StackStatus.Open || s.OccurrencesAreCritical || s.NotDuplicateStackIds is { Count: > 0 }))
                continue;

            var project = await _projectRepository.GetByIdAsync(wi.ProjectId, o => o.Cache(false));
            if (project is null || ProjectStackingRules.Get(project.StackingRules).Rules.Count >= MaximumRules)
                return;

            // Someone turned the rule into a comment to stop it.
            if (project.StackingRules?.Contains(StackingRuleParser.Quote(template.Pattern), StringComparison.Ordinal) is true)
                continue;

            var target = template.Stacks.MaxBy(s => s.TotalOccurrences)!;
            string? messagePattern = template.Pattern;
            foreach (string[] sourceIds in template.Stacks.Where(s => !ReferenceEquals(s, target)).Select(s => s.Id).Chunk(StackMergeService.MaximumSources))
            {
                string? error = await _stackMergeService.MergeAsync(wi.ProjectId, target.Id, sourceIds, messagePattern);
                if (error is not null)
                {
                    Log.LogInformation("Did not put {StackCount} log stacks in {StackId}: {Reason}", sourceIds.Length, target.Id, error);
                    break;
                }

                // The first merge adds the rule.
                messagePattern = null;
                Log.LogInformation("Put {StackCount} log stacks that only differ in a value in {StackId}", sourceIds.Length, target.Id);
            }
        }
    }

    internal static string GetLockKey(string projectId) => String.Concat("Project:", projectId, ":learn-log-messages");
}
