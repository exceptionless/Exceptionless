using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Services;
using Foundatio.Jobs;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Jobs.WorkItemHandlers;

public sealed class MergeStacksWorkItemHandler : WorkItemHandlerBase
{
    private readonly StackMergeService _stackMergeService;

    public MergeStacksWorkItemHandler(StackMergeService stackMergeService, ILoggerFactory loggerFactory) : base(loggerFactory)
    {
        _stackMergeService = stackMergeService;
    }

    public override async Task HandleItemAsync(WorkItemContext context)
    {
        var wi = context.GetData<MergeStacksWorkItem>()!;
        using var _ = Log.BeginScope(new ExceptionlessState().Organization(wi.OrganizationId).Project(wi.ProjectId));

        string? error = await _stackMergeService.MergeAsync(wi.ProjectId, wi.TargetStackId, [wi.SourceStackId],
            canMerge: (target, source) => !target.IsNotDuplicateOf(source) && AssignToStackAction.HaveSameDecision(target, source));
        if (error is null)
            Log.LogInformation("Merged stack {SourceStackId} into {StackId}: their errors have the same signature now", wi.SourceStackId, wi.TargetStackId);
        else
            Log.LogInformation("Did not merge stack {SourceStackId} into {StackId}: {Reason}", wi.SourceStackId, wi.TargetStackId, error);
    }
}
