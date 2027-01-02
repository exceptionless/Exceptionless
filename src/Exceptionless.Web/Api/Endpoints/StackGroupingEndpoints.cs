using Exceptionless.Core.Authorization;
using Exceptionless.Core.Models;
using Exceptionless.Web.Api.Filters;
using Exceptionless.Web.Api.Infrastructure;
using Exceptionless.Web.Api.Messages;
using Exceptionless.Web.Api.Results;
using Exceptionless.Web.Models;
using Exceptionless.Web.Utility.OpenApi;
using Foundatio.Mediator;
using Microsoft.AspNetCore.Mvc;
using HttpIResult = Microsoft.AspNetCore.Http.IResult;

namespace Exceptionless.Web.Api.Endpoints;

public static class StackGroupingEndpoints
{
    public static IEndpointRouteBuilder MapStackGroupingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("api/v2")
            .AddEndpointFilter<AutoValidationEndpointFilter>()
            .WithTags("Stack");

        group.MapGet("stacks/{id:objectid}/grouping", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<StackGrouping>>(new GetStackGrouping(id, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.StacksReadPolicy)
        .Produces<StackGrouping>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Get grouping")
        .WithDescription("Says which events go to the stack, which stacks were merged into it, and which others look like the same problem.")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new() { ["id"] = "The identifier of the stack." },
            ResponseDescriptions = new() { ["404"] = "The stack could not be found." }
        });

        group.MapGet("organizations/{organizationId:objectid}/duplicate-stacks", async (string organizationId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? projectId = null)
            => (await mediator.InvokeAsync<Result<IReadOnlyList<DuplicateStackGroup>>>(new GetDuplicateStacks(organizationId, projectId, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.StacksReadPolicy)
        .Produces<IReadOnlyList<DuplicateStackGroup>>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Get duplicate stacks")
        .WithDescription("Groups of open stacks with recent events that look like one problem, so they can be merged. Updated every few minutes.")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["organizationId"] = "The identifier of the organization.",
                ["projectId"] = "Only return the stacks of this project.",
            },
            ResponseDescriptions = new() { ["404"] = "The organization could not be found." }
        });

        group.MapPost("stacks/{id:objectid}/merge", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] MergeStacksRequest request)
            => (await mediator.InvokeAsync<Result<Stack>>(new MergeStacks(id, request, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.StacksWritePolicy)
        .Produces<Stack>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .WithSummary("Merge stacks")
        .WithDescription("Merges other stacks of the project into this one, which keeps its title and status. Future events of the merged stacks go to this one too. The merge can be undone with separate.")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new() { ["id"] = "The identifier of the stack to keep." },
            RequestBodyDescription = "The stacks to merge.",
            ResponseDescriptions = new()
            {
                ["200"] = "The stacks were merged. Their events move in the background.",
                ["404"] = "The stack could not be found.",
                ["422"] = "The stacks can't be merged.",
            }
        });

        group.MapPost("stacks/{id:objectid}/separate", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] SeparateStackRequest request)
            => (await mediator.InvokeAsync<Result<Stack>>(new SeparateStack(id, request, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.StacksWritePolicy)
        .Produces<Stack>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .WithSummary("Separate a merged stack")
        .WithDescription("Undoes a merge. The merged stack comes back with the status it had and gets its events back.")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new() { ["id"] = "The identifier of the stack that the other one was merged into." },
            RequestBodyDescription = "The merged stack.",
            ResponseDescriptions = new()
            {
                ["200"] = "The stack that was separated. Its events move in the background.",
                ["404"] = "The stack could not be found.",
                ["422"] = "The stack isn't merged into this one.",
            }
        });

        group.MapPost("stacks/{id:objectid}/not-duplicates", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] NotDuplicateStacksRequest request)
            => (await mediator.InvokeAsync<Result>(new MarkStacksNotDuplicates(id, request, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.StacksWritePolicy)
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Mark as not duplicates")
        .WithDescription("Stops suggesting the stacks as duplicates of this one.")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new() { ["id"] = "The identifier of the stack." },
            RequestBodyDescription = "The stacks that are a different problem.",
            ResponseDescriptions = new()
            {
                ["200"] = "The stacks aren't suggested anymore.",
                ["404"] = "The stack could not be found.",
            }
        });

        group.MapDelete("stacks/{id:objectid}/not-duplicates/{stackIds:objectids}", async (string id, string stackIds, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result>(new RemoveStacksNotDuplicates(id, stackIds, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.StacksWritePolicy)
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Remove the not duplicates mark")
        .WithDescription("Takes back that the stacks aren't duplicates of this one, so they can be suggested again.")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the stack.",
                ["stackIds"] = "A comma-delimited list of the other stacks' identifiers."
            },
            ResponseDescriptions = new()
            {
                ["200"] = "The stacks can be suggested again.",
                ["404"] = "The stack could not be found.",
            }
        });

        return endpoints;
    }
}
