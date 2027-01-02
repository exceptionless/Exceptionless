using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Exceptionless.Core.Authorization;
using Exceptionless.Core.Models;
using Exceptionless.Core.Services;
using Exceptionless.Core.Stacking;
using Exceptionless.Web.Api.Messages;
using Exceptionless.Web.Models;
using Foundatio.Mediator;
using ModelContextProtocol.Server;

namespace Exceptionless.Web.Mcp;

/// <summary>
/// Tools for which events share a stack. They go through the same handlers as the app, so they follow the same rules.
/// </summary>
public sealed partial class ExceptionlessMcpTools
{
    private const int MaximumDuplicateGroups = 10;
    private const string OptionalStackProjectIdDescription = "Optional Exceptionless project id. When supplied, it must own the stack; it is not required for direct lookup by stackId.";
    private const string RulesProjectIdDescription = "Optional Exceptionless project id. May be omitted when only one project is accessible.";
    private const string RemoveRulesDescription = "Optional rules to remove, each copied exactly from get_stacking_rules. Every other rule is kept.";

    private const string AddRulesDescription = """
        Rules to add, one per line: matchers, ->, then an action. Matching is type: for the exception type and message: for the whole message, where * matches anything and values with spaces are quoted. Several matchers on a line must all match, and commas separate alternatives.
        type:System.TimeoutException message:"*payment gateway*" -> group payment-timeout puts every match in one stack.
        type:HttpRequestException -> split http gives matches stacks of their own, so they no longer share one with other errors.
        source:Acme.Auth message:"User * signed in" -> group user-signed-in does the same for the log messages of one source. Add level:error to keep a rule to one log level.
        path:**/legacy-vendor/** -> library and namespace:Acme.Plugins -> app say which code is not the developer's own and which is.
        message:"Tenant * is over quota" -> message "Tenant is over quota" leaves the part that varies out of the message.
        """;

    [McpServerTool(Name = "get_stack_grouping", Title = "Get stack grouping", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Explains why events are in a stack together, and lists the stacks merged into it and the stacks that look like the same problem, with the reasons. Use this for questions about why something was or wasn't grouped.")]
    public async Task<McpResponse<McpStackGroupingResult>> GetStackGroupingAsync(
        [Description("The Exceptionless stack id.")]
        string stackId,
        [Description(OptionalStackProjectIdDescription)]
        string? projectId = null)
    {
        try
        {
            EnsureScope(AuthorizationRoles.StacksRead);
            if (!TryValidateStackIds(stackId, projectId, out var idError))
                return McpResponse<McpStackGroupingResult>.Failed(idError);

            var stack = await GetAccessibleStackAsync(stackId, projectId);
            var result = await _mediator.InvokeAsync<Result<StackGrouping>>(new GetStackGrouping(stack.Id, Request.HttpContext));
            if (!result.IsSuccess)
                return McpResponse<McpStackGroupingResult>.Failed(ToResultError(result, "Unable to explain the stack."));

            return McpResponse<McpStackGroupingResult>.Success(new McpStackGroupingResult(
                ToStackResult(stack),
                result.Value.Explanation,
                result.Value.MergedStacks.Select(s => ToRelatedStackResult(s)).ToList(),
                result.Value.Duplicates.Select(s => ToRelatedStackResult(s, s.Reasons)).ToList()));
        }
        catch (Exception ex) when (IsLookupError(ex))
        {
            return McpResponse<McpStackGroupingResult>.Failed(ToLookupError("Stack", stackId, ex));
        }
        catch (Exception ex) when (IsExpectedToolError(ex))
        {
            return McpResponse<McpStackGroupingResult>.Failed(McpErrors.QueryFailed("Unable to explain the stack. Check the stack id."));
        }
    }

    [McpServerTool(Name = "find_duplicate_stacks", Title = "Find duplicate stacks", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Finds a project's recent stacks that look like one problem, such as the same failure reported from two places, with the reasons. Use merge_stacks to put a group in one stack.")]
    public async Task<McpResponse<McpListData<McpDuplicateStackGroup>>> FindDuplicateStacksAsync(
        [Description(RulesProjectIdDescription)]
        string? projectId = null)
    {
        try
        {
            EnsureScope(AuthorizationRoles.StacksRead);
            var (project, projectError) = await ResolveStackingProjectAsync(projectId);
            if (project is null)
                return McpResponse<McpListData<McpDuplicateStackGroup>>.Failed(projectError!);

            var result = await _mediator.InvokeAsync<Result<IReadOnlyList<DuplicateStackGroup>>>(new GetDuplicateStacks(project.OrganizationId, project.Id, Request.HttpContext));
            if (!result.IsSuccess)
                return McpResponse<McpListData<McpDuplicateStackGroup>>.Failed(ToResultError(result, "Unable to find duplicate stacks."));

            var groups = result.Value.Take(MaximumDuplicateGroups)
                .Select(g => new McpDuplicateStackGroup(ToRelatedStackResult(g.Stack), g.Duplicates.Select(s => ToRelatedStackResult(s, s.Reasons)).ToList()))
                .ToList();
            return McpResponse<McpListData<McpDuplicateStackGroup>>.Success(
                new McpListData<McpDuplicateStackGroup>(groups, result.Value.Count),
                result.Value.Count > groups.Count ? $"Showing {groups.Count} of {result.Value.Count} groups." : null);
        }
        catch (Exception ex) when (IsLookupError(ex))
        {
            return McpResponse<McpListData<McpDuplicateStackGroup>>.Failed(ToLookupError("Project", projectId ?? "current authorization", ex));
        }
        catch (Exception ex) when (IsExpectedToolError(ex))
        {
            return McpResponse<McpListData<McpDuplicateStackGroup>>.Failed(McpErrors.QueryFailed("Unable to find duplicate stacks. Check the project id."));
        }
    }

    [McpServerTool(Name = "merge_stacks", Title = "Merge stacks", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Puts stacks that are the same problem in one stack. Their events, and new ones like them, go to the stack that is kept, which keeps its status. separate_stack undoes it. The stacks must be in the same project and have the same type.")]
    public async Task<McpResponse<McpStackUpdateResult>> MergeStacksAsync(
        [Description("The id of the stack to keep, usually the one with the most events.")]
        string stackId,
        [Description("The ids of the stacks to merge into it.")]
        [MinLength(1)]
        [MaxLength(StackMergeService.MaximumSources)]
        string[] mergeStackIds,
        [Description("For log stacks only: what their messages have in common, with * where they differ, such as User * signed in. New messages like it then go to this stack too. This renames the stack and adds a stacking rule to the project.")]
        string? messagePattern = null,
        [Description(OptionalStackProjectIdDescription)]
        string? projectId = null)
    {
        try
        {
            EnsureScope(AuthorizationRoles.StacksWrite);
            if (!TryValidateStackIds(stackId, projectId, out var idError))
                return McpResponse<McpStackUpdateResult>.Failed(idError);

            if (mergeStackIds is not { Length: > 0 and <= StackMergeService.MaximumSources })
                return McpResponse<McpStackUpdateResult>.Failed(new McpErrorInfo(McpErrorCodes.InvalidArgument, $"Pass 1 to {StackMergeService.MaximumSources} mergeStackIds."));

            foreach (string mergeStackId in mergeStackIds)
            {
                if (!TryValidateId(mergeStackId, "mergeStackIds", out idError))
                    return McpResponse<McpStackUpdateResult>.Failed(idError);
            }

            var stack = await GetAccessibleStackForWriteAsync(stackId, projectId);
            var request = new MergeStacksRequest { StackIds = mergeStackIds, MessagePattern = NullIfBlank(messagePattern) };
            var result = await _mediator.InvokeAsync<Result<Stack>>(new MergeStacks(stack.Id, request, Request.HttpContext));
            if (!result.IsSuccess)
                return McpResponse<McpStackUpdateResult>.Failed(ToResultError(result, "Unable to merge the stacks."));

            return McpResponse<McpStackUpdateResult>.Success(new McpStackUpdateResult(ToStackResult(result.Value), true, $"Merged {mergeStackIds.Length} stacks into {stack.Id}. Their events move to it in the background."));
        }
        catch (Exception ex) when (IsLookupError(ex))
        {
            return McpResponse<McpStackUpdateResult>.Failed(ToLookupError("Stack", stackId, ex));
        }
        catch (Exception ex) when (IsExpectedToolError(ex))
        {
            return McpResponse<McpStackUpdateResult>.Failed(McpErrors.QueryFailed("Unable to merge the stacks. Check the stack ids."));
        }
    }

    [McpServerTool(Name = "separate_stack", Title = "Separate stack", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Undoes a merge: the merged stack comes back with its events and the status it had. Find its id under merged_stacks with get_stack_grouping.")]
    public async Task<McpResponse<McpStackUpdateResult>> SeparateStackAsync(
        [Description("The id of the stack it was merged into.")]
        string stackId,
        [Description("The id of the merged stack to bring back.")]
        string mergedStackId,
        [Description(OptionalStackProjectIdDescription)]
        string? projectId = null)
    {
        try
        {
            EnsureScope(AuthorizationRoles.StacksWrite);
            if (!TryValidateStackIds(stackId, projectId, out var idError) || !TryValidateId(mergedStackId, "mergedStackId", out idError))
                return McpResponse<McpStackUpdateResult>.Failed(idError);

            var stack = await GetAccessibleStackForWriteAsync(stackId, projectId);
            var result = await _mediator.InvokeAsync<Result<Stack>>(new SeparateStack(stack.Id, new SeparateStackRequest { StackId = mergedStackId }, Request.HttpContext));
            if (!result.IsSuccess)
                return McpResponse<McpStackUpdateResult>.Failed(ToResultError(result, "Unable to separate the stack."));

            return McpResponse<McpStackUpdateResult>.Success(new McpStackUpdateResult(ToStackResult(result.Value), true, $"Separated {result.Value.Id} from {stack.Id}. Its events move back in the background."));
        }
        catch (Exception ex) when (IsLookupError(ex))
        {
            return McpResponse<McpStackUpdateResult>.Failed(ToLookupError("Stack", stackId, ex));
        }
        catch (Exception ex) when (IsExpectedToolError(ex))
        {
            return McpResponse<McpStackUpdateResult>.Failed(McpErrors.QueryFailed("Unable to separate the stack. Check the stack ids."));
        }
    }

    [McpServerTool(Name = "get_stacking_rules", Title = "Get stacking rules", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Gets the stacking rules a project added to change which errors and logs share a stack. Built-in rules for each platform and framework apply after them and aren't listed.")]
    public async Task<McpResponse<McpStackingRulesResult>> GetStackingRulesAsync(
        [Description(RulesProjectIdDescription)]
        string? projectId = null)
    {
        try
        {
            EnsureScope(AuthorizationRoles.ProjectsRead);
            var (project, projectError) = await ResolveStackingProjectAsync(projectId);
            if (project is null)
                return McpResponse<McpStackingRulesResult>.Failed(projectError!);

            return McpResponse<McpStackingRulesResult>.Success(ToStackingRulesResult(project, project.StackingRules, false));
        }
        catch (Exception ex) when (IsLookupError(ex))
        {
            return McpResponse<McpStackingRulesResult>.Failed(ToLookupError("Project", projectId ?? "current authorization", ex));
        }
    }

    [McpServerTool(Name = "test_stacking_rules", Title = "Test stacking rules", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Shows which of a project's recent errors would be combined or divided by a change to its stacking rules, without saving it. Always test a change before update_stacking_rules. Log messages aren't part of the test.")]
    public async Task<McpResponse<StackingPreview>> TestStackingRulesAsync(
        [Description(AddRulesDescription)]
        string? addRules = null,
        [Description(RemoveRulesDescription)]
        string[]? removeRules = null,
        [Description(RulesProjectIdDescription)]
        string? projectId = null)
    {
        try
        {
            EnsureScope(AuthorizationRoles.ProjectsRead);
            EnsureScope(AuthorizationRoles.EventsRead);
            var (project, projectError) = await ResolveStackingProjectAsync(projectId);
            if (project is null)
                return McpResponse<StackingPreview>.Failed(projectError!);

            if (!TryChangeRules(project.StackingRules, addRules, removeRules, out string rules, out var rulesError))
                return McpResponse<StackingPreview>.Failed(rulesError);

            var request = new TestStackingRules { Rules = rules, DisabledRules = project.DisabledStackingRules?.ToList() };
            var result = await _mediator.InvokeAsync<Result<StackingPreview>>(new TestProjectStackingRules(project.Id, request, Request.HttpContext));
            return result.IsSuccess
                ? McpResponse<StackingPreview>.Success(result.Value)
                : McpResponse<StackingPreview>.Failed(ToResultError(result, "Unable to test the stacking rules."));
        }
        catch (Exception ex) when (IsLookupError(ex))
        {
            return McpResponse<StackingPreview>.Failed(ToLookupError("Project", projectId ?? "current authorization", ex));
        }
        catch (Exception ex) when (IsExpectedToolError(ex))
        {
            return McpResponse<StackingPreview>.Failed(McpErrors.QueryFailed("Unable to test the stacking rules. Check the project id and the rules."));
        }
    }

    [McpServerTool(Name = "update_stacking_rules", Title = "Update stacking rules", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Adds or removes a project's own stacking rules, which changes how its new errors and logs are grouped for everyone. To put stacks that already exist together, use merge_stacks instead, which needs no rule.")]
    public async Task<McpResponse<McpStackingRulesResult>> UpdateStackingRulesAsync(
        [Description(AddRulesDescription)]
        string? addRules = null,
        [Description(RemoveRulesDescription)]
        string[]? removeRules = null,
        [Description(RulesProjectIdDescription)]
        string? projectId = null)
    {
        try
        {
            EnsureScope(AuthorizationRoles.StacksWrite);
            var (project, projectError) = await ResolveStackingProjectAsync(projectId);
            if (project is null)
                return McpResponse<McpStackingRulesResult>.Failed(projectError!);

            if (!TryChangeRules(project.StackingRules, addRules, removeRules, out string rules, out var rulesError))
                return McpResponse<McpStackingRulesResult>.Failed(rulesError);

            var result = await _mediator.InvokeAsync<Result<ProjectStackingSettings>>(new ChangeProjectStackingSettings(project.Id, new UpdateProjectStackingSettings { Rules = rules }, Request.HttpContext));
            if (!result.IsSuccess)
                return McpResponse<McpStackingRulesResult>.Failed(ToResultError(result, "Unable to change the stacking rules."));

            return McpResponse<McpStackingRulesResult>.Success(ToStackingRulesResult(project, result.Value.Rules, true));
        }
        catch (Exception ex) when (IsLookupError(ex))
        {
            return McpResponse<McpStackingRulesResult>.Failed(ToLookupError("Project", projectId ?? "current authorization", ex));
        }
        catch (Exception ex) when (IsExpectedToolError(ex))
        {
            return McpResponse<McpStackingRulesResult>.Failed(McpErrors.QueryFailed("Unable to change the stacking rules. Check the project id and the rules."));
        }
    }

    private async Task<(Project? Project, McpErrorInfo? Error)> ResolveStackingProjectAsync(string? projectId)
    {
        if (projectId is not null && !TryValidateId(projectId, "projectId", out var idError))
            return (null, idError);

        var context = await _mcpContextService.ResolveProjectAsync(projectId);
        if (!context.Succeeded)
            return (null, context.Error);

        // The rules to add to have to be the saved ones, not a cached copy.
        var project = await _projectRepository.GetByIdAsync(context.Project!.Id);
        return project is null ? (null, McpErrors.NotFound("Project not found.")) : (project, null);
    }

    private static bool TryValidateStackIds(string stackId, string? projectId, out McpErrorInfo error)
        => TryValidateId(stackId, "stackId", out error) && (projectId is null || TryValidateId(projectId, "projectId", out error));

    /// <summary>
    /// Changes only the rules that were asked for, so a model that forgets one of the project's other rules can't remove it.
    /// </summary>
    private static bool TryChangeRules(string? rules, string? addRules, string[]? removeRules, out string changedRules, out McpErrorInfo error)
    {
        changedRules = String.Empty;
        error = null!;
        addRules = NullIfBlank(addRules);
        var removed = removeRules?.Select(r => r.Trim()).Where(r => r.Length > 0).ToHashSet(StringComparer.Ordinal) ?? [];
        if (addRules is null && removed.Count == 0)
        {
            error = new McpErrorInfo(McpErrorCodes.InvalidArgument, "Pass addRules, removeRules, or both.");
            return false;
        }

        var lines = (rules ?? String.Empty).ReplaceLineEndings("\n").Split('\n').ToList();
        string? unknown = removed.FirstOrDefault(r => !lines.Exists(l => String.Equals(l.Trim(), r, StringComparison.Ordinal)));
        if (unknown is not null)
        {
            error = new McpErrorInfo(McpErrorCodes.InvalidArgument, $"The project has no rule '{unknown}'. Copy the rule from get_stacking_rules.");
            return false;
        }

        lines.RemoveAll(l => removed.Contains(l.Trim()));
        if (addRules is not null)
            lines.Add(addRules.Trim());

        changedRules = String.Join('\n', lines).Trim();
        return true;
    }

    private static McpStackingRulesResult ToStackingRulesResult(Project project, string? rules, bool changed)
        => new(project.Id, project.Name, rules ?? String.Empty, $"/api/v2/projects/{project.Id}/stacking", changed);

    private static McpRelatedStackResult ToRelatedStackResult(RelatedStack stack, IReadOnlyList<string>? reasons = null)
        => new(stack.Id, stack.Title, stack.Type, stack.Status.ToString().ToLowerInvariant(), stack.TotalOccurrences, stack.FirstOccurrence, stack.LastOccurrence, $"/api/v2/stacks/{stack.Id}", reasons);
}
