using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Exceptionless.Core.Stacking;
using Exceptionless.Web.Api.Infrastructure;
using Exceptionless.Web.Api.Messages;
using Exceptionless.Web.Api.Results;
using Exceptionless.Web.Assistant;
using Exceptionless.Web.Extensions;
using Exceptionless.Web.Models;
using Foundatio.Mediator;
using Foundatio.Repositories;

namespace Exceptionless.Web.Api.Handlers;

/// <summary>Explains, merges and separates stacks.</summary>
public class StackGroupingHandler(
    IStackRepository stackRepository,
    IOrganizationRepository organizationRepository,
    IProjectRepository projectRepository,
    StackMergeService stackMergeService,
    StackDuplicateService stackDuplicateService,
    AssistantDuplicateService assistantDuplicateService,
    ILogger<StackGroupingHandler> logger)
{
    private const string SuspendedMessage = "Unable to view stack occurrences for the suspended organization.";

    public async Task<Result<StackGrouping>> Handle(GetStackGrouping message)
    {
        var stack = await GetStackAsync(message.Id, message.Context);
        if (stack is null)
            return Result.NotFound("Stack not found.");

        var organization = await organizationRepository.GetByIdAsync(stack.OrganizationId, o => o.Cache());
        if (organization is null)
            return Result.NotFound("Organization not found.");

        if (organization.IsSuspended)
            return Result.Invalid(ValidationError.Create(ApiValidationErrorIdentifiers.PlanLimit, SuspendedMessage));

        var mergedStacks = await stackRepository.GetMergedStacksAsync(stack.ProjectId, [stack.Id]);
        var duplicates = await stackDuplicateService.GetDuplicatesAsync(stack);
        var notDuplicates = await stackRepository.GetNotDuplicatesAsync(stack);
        var previousStack = stack.PreviousStackId is null ? null : await stackRepository.GetByIdAsync(stack.PreviousStackId, o => o.Cache());

        return new StackGrouping
        {
            Explanation = StackExplanation.Describe(stack),
            MergedStacks = mergedStacks.OrderByDescending(s => s.MergedUtc).Select(s => new MergedStack
            {
                Id = s.Id,
                Type = s.Type,
                Title = s.Title,
                Status = s.Status,
                TotalOccurrences = s.TotalOccurrences,
                FirstOccurrence = s.FirstOccurrence,
                LastOccurrence = s.LastOccurrence,
                MergedUtc = s.MergedUtc
            }).ToList(),
            Duplicates = duplicates.Select(ToSimilarStack).ToList(),
            NotDuplicates = notDuplicates.Where(s => !String.Equals(s.Id, stack.PreviousStackId, StringComparison.Ordinal)).Select(ToRelatedStack).ToList(),
            PreviousStack = previousStack is null ? null : ToRelatedStack(previousStack)
        };
    }

    public async Task<Result<IReadOnlyList<DuplicateStackGroup>>> Handle(GetDuplicateStacks message)
    {
        if (!message.Context.Request.CanAccessOrganization(message.OrganizationId))
            return Result.NotFound("Organization not found.");

        var organization = await organizationRepository.GetByIdAsync(message.OrganizationId, o => o.Cache());
        if (organization is null)
            return Result.NotFound("Organization not found.");

        if (organization.IsSuspended)
            return Result.Invalid(ValidationError.Create(ApiValidationErrorIdentifiers.PlanLimit, SuspendedMessage));

        await assistantDuplicateService.StartAsync(message.Context.Request, organization.Id, message.ProjectId);
        var groups = await stackDuplicateService.GetGroupsAsync(organization.Id, message.ProjectId);
        var projects = await projectRepository.GetByIdsAsync(groups.Select(g => g.Stack.ProjectId).Distinct(StringComparer.Ordinal).ToArray(), o => o.Cache());
        var projectNames = projects.ToDictionary(p => p.Id, p => p.Name);
        return groups.Select(g => new DuplicateStackGroup
        {
            ProjectId = g.Stack.ProjectId,
            ProjectName = projectNames.GetValueOrDefault(g.Stack.ProjectId),
            Stack = ToRelatedStack(g.Stack),
            Duplicates = g.Duplicates.Select(ToSimilarStack).ToList()
        }).ToList();
    }

    public async Task<Result<Stack>> Handle(MergeStacks message)
    {
        var target = await GetStackAsync(message.Id, message.Context);
        if (target is null)
            return Result.NotFound("Stack not found.");

        using var _ = logger.BeginScope(new ExceptionlessState().Organization(target.OrganizationId).Project(target.ProjectId).Tag("Merge").SetHttpContext(message.Context));
        string? error = await stackMergeService.MergeAsync(target.ProjectId, target.Id, message.Request.StackIds, message.Request.MessagePattern);
        if (error is not null)
            return Result.Invalid(ValidationError.Create(message.Request.MessagePattern is null ? "stack_ids" : "message_pattern", error));

        logger.LogInformation("User merged {StackCount} stacks into {StackId}", message.Request.StackIds.Count, target.Id);
        return (await GetStackAsync(target.Id, message.Context))!;
    }

    public async Task<Result<Stack>> Handle(SeparateStack message)
    {
        var target = await GetStackAsync(message.Id, message.Context);
        if (target is null)
            return Result.NotFound("Stack not found.");

        using var _ = logger.BeginScope(new ExceptionlessState().Organization(target.OrganizationId).Project(target.ProjectId).Tag("Separate").SetHttpContext(message.Context));
        string? error = await stackMergeService.SeparateAsync(target.ProjectId, target.Id, message.Request.StackId);
        if (error is not null)
            return Result.Invalid(ValidationError.Create("stack_id", error));

        logger.LogInformation("User separated stack {SeparatedStackId} from {StackId}", message.Request.StackId, target.Id);
        return (await GetStackAsync(message.Request.StackId, message.Context))!;
    }

    public async Task<Result> Handle(MarkStacksNotDuplicates message)
    {
        var stack = await GetStackAsync(message.Id, message.Context);
        if (stack is null)
            return Result.NotFound("Stack not found.");

        var others = await GetOtherStacksAsync(stack, message.Request.StackIds);
        if (others.Count == 0)
            return Result.NotFound("Stacks not found.");

        await stackRepository.AddNotDuplicatesAsync(stack, others.Select(s => s.Id).ToList());
        return Result.Success();
    }

    public async Task<Result> Handle(RemoveStacksNotDuplicates message)
    {
        var stack = await GetStackAsync(message.Id, message.Context);
        if (stack is null)
            return Result.NotFound("Stack not found.");

        var others = await GetOtherStacksAsync(stack, message.StackIds.FromDelimitedString());
        if (others.Count == 0)
            return Result.NotFound("Stacks not found.");

        await stackRepository.RemoveNotDuplicatesAsync(stack, others);
        await stackDuplicateService.ResetGroupsAsync(stack.OrganizationId, stack.ProjectId);
        return Result.Success();
    }

    private async Task<IReadOnlyCollection<Stack>> GetOtherStacksAsync(Stack stack, IEnumerable<string> ids)
    {
        var stacks = await stackRepository.GetByIdsAsync(ids.Distinct(StringComparer.Ordinal).ToArray(), o => o.Cache());
        return stacks.Where(s => String.Equals(s.ProjectId, stack.ProjectId, StringComparison.Ordinal) && !String.Equals(s.Id, stack.Id, StringComparison.Ordinal)).ToList();
    }

    private async Task<Stack?> GetStackAsync(string id, HttpContext httpContext)
    {
        var stack = await stackRepository.GetByIdAsync(id, o => o.Cache(false));
        return stack is not null && httpContext.Request.CanAccessOrganization(stack.OrganizationId) ? stack : null;
    }

    private static RelatedStack ToRelatedStack(Stack stack) => new()
    {
        Id = stack.Id,
        Type = stack.Type,
        Title = stack.Title,
        Status = stack.Status,
        TotalOccurrences = stack.TotalOccurrences,
        FirstOccurrence = stack.FirstOccurrence,
        LastOccurrence = stack.LastOccurrence
    };

    private static SimilarStack ToSimilarStack(StackDuplicate duplicate) => new()
    {
        Id = duplicate.Stack.Id,
        Type = duplicate.Stack.Type,
        Title = duplicate.Stack.Title,
        Status = duplicate.Stack.Status,
        TotalOccurrences = duplicate.Stack.TotalOccurrences,
        FirstOccurrence = duplicate.Stack.FirstOccurrence,
        LastOccurrence = duplicate.Stack.LastOccurrence,
        Reasons = duplicate.Reasons
    };
}
