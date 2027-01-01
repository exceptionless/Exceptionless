using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Foundatio.Jobs;
using Foundatio.Repositories;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Jobs.WorkItemHandlers;

public sealed class MergeStacksWorkItemHandler : WorkItemHandlerBase
{
    private readonly IStackRepository _stackRepository;
    private readonly StackMergeService _stackMergeService;

    public MergeStacksWorkItemHandler(IStackRepository stackRepository, StackMergeService stackMergeService, ILoggerFactory loggerFactory) : base(loggerFactory)
    {
        _stackRepository = stackRepository;
        _stackMergeService = stackMergeService;
    }

    public override async Task HandleItemAsync(WorkItemContext context)
    {
        var wi = context.GetData<MergeStacksWorkItem>()!;
        using var _ = Log.BeginScope(new ExceptionlessState().Organization(wi.OrganizationId).Project(wi.ProjectId));

        // Someone may have changed either stack since the event that showed they're the same problem.
        var target = await _stackRepository.GetByIdAsync(wi.TargetStackId, o => o.Cache(false));
        var source = await _stackRepository.GetByIdAsync(wi.SourceStackId, o => o.Cache(false));
        if (target is null || source is null || target.IsDeleted || source.IsDeleted || target.IsNotDuplicateOf(source) || !AssignToStackAction.HaveSameDecision(target, source))
            return;

        string? error = await _stackMergeService.MergeAsync(wi.ProjectId, wi.TargetStackId, [wi.SourceStackId]);
        if (error is null)
            Log.LogInformation("Merged stack {SourceStackId} into {StackId}: their errors have the same signature now", wi.SourceStackId, wi.TargetStackId);
        else
            Log.LogInformation("Did not merge stack {SourceStackId} into {StackId}: {Reason}", wi.SourceStackId, wi.TargetStackId, error);
    }
}
