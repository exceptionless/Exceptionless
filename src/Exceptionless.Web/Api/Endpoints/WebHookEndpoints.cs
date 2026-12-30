using System.Text.Json;
using Exceptionless.Core.Authorization;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Web.Api.Filters;
using Exceptionless.Web.Api.Results;
using Exceptionless.Web.Models;
using Exceptionless.Web.Utility.OpenApi;
using Foundatio.Mediator;
using Microsoft.AspNetCore.Mvc;
using HttpIResult = Microsoft.AspNetCore.Http.IResult;
using WebHookMessages = Exceptionless.Web.Api.Messages;

namespace Exceptionless.Web.Api.Endpoints;

public static class WebHookEndpoints
{
    public static IEndpointRouteBuilder MapWebHookEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("api/v2")
            .RequireAuthorization(AuthorizationRoles.ClientPolicy)
            .AddEndpointFilter<AutoValidationEndpointFilter>()
            .WithTags("WebHook");

        group.MapGet("projects/{projectId:objectid}/webhooks", async (string projectId, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, int page = 1, int limit = 10)
            => (await mediator.InvokeAsync<Result<PagedResult<WebHook>>>(new WebHookMessages.GetWebHooksByProject(projectId, page, limit))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces<IReadOnlyCollection<WebHook>>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Get by project")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["projectId"] = "The identifier of the project.",
                ["page"] = "The page parameter is used for pagination. This value must be greater than 0.",
                ["limit"] = "A limit on the number of objects to be returned. Limit can range between 1 and 100 items.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The project could not be found.",
            }
        });

        group.MapGet("webhooks/{id:objectid}", async (string id, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<WebHook>>(new WebHookMessages.GetWebHookById(id))).ToHttpResult(resultMapper))
        .WithName("GetWebHookById")
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces<WebHook>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Get by id")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the web hook.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The web hook could not be found.",
            }
        });

        group.MapPost("webhooks", async (IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] NewWebHook webHook) =>
        {
            var requiredFieldValidation = ValidateRequiredFields(webHook);
            if (requiredFieldValidation is not null)
                return requiredFieldValidation;

            return (await mediator.InvokeAsync<Result<WebHook>>(new WebHookMessages.CreateWebHook(webHook))).ToHttpResult(resultMapper);
        })
        .Accepts<NewWebHook>("application/json", "application/*+json")
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces<WebHook>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .WithSummary("Create")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyDescription = "The web hook.",
            ResponseDescriptions = new()
            {
                ["201"] = "Created",
                ["400"] = "An error occurred while creating the web hook.",
                ["409"] = "The web hook already exists.",
            }
        });

        group.MapPost("webhooks/{id:objectid}/test", async (string id, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<WebHookTestResult>>(new WebHookMessages.SendTestWebHook(id))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces<WebHookTestResult>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status426UpgradeRequired)
        .WithSummary("Send test")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the web hook.",
            },
            ResponseDescriptions = new()
            {
                ["200"] = "The test was sent. The status code is null if the endpoint did not respond.",
                ["400"] = "The web hook is disabled, does not belong to a project, or never sends a payload for its URL and event types.",
                ["404"] = "The web hook could not be found.",
                ["426"] = "The organization's plan does not include web hooks.",
            }
        });

        group.MapDelete("webhooks/{ids:objectids}", async (string ids, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<ModelActionResults>>(new WebHookMessages.DeleteWebHooks(ids.FromDelimitedString()))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces<WorkInProgressResult>(StatusCodes.Status202Accepted)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status500InternalServerError)
        .WithSummary("Remove")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["ids"] = "A comma-delimited list of web hook identifiers.",
            },
            ResponseDescriptions = new()
            {
                ["202"] = "Accepted",
                ["400"] = "One or more validation errors occurred.",
                ["404"] = "One or more web hooks were not found.",
                ["500"] = "An error occurred while deleting one or more web hooks.",
            }
        });

        group.MapPost("webhooks/subscribe", async (IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] JsonDocument data)
            => (await mediator.InvokeAsync<Result<WebHook>>(new WebHookMessages.SubscribeWebHook(data, 1))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .ExcludeFromDescription();

        endpoints.MapPost("api/v{apiVersion:int=2}/webhooks/subscribe", async (int apiVersion, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] JsonDocument data)
            => (await mediator.InvokeAsync<Result<WebHook>>(new WebHookMessages.SubscribeWebHook(data, apiVersion))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .ExcludeFromDescription();

        group.MapPost("webhooks/unsubscribe", async (IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] JsonDocument data)
            => (await mediator.InvokeAsync<Result>(new WebHookMessages.UnsubscribeWebHook(data))).ToHttpResult(resultMapper))
        .AllowAnonymous()
        .ExcludeFromDescription();

        group.MapGet("webhooks/test", async (IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<object[]>>(new WebHookMessages.TestWebHook())).ToHttpResult(resultMapper))
        .ExcludeFromDescription();

        group.MapPost("webhooks/test", async (IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<object[]>>(new WebHookMessages.TestWebHook())).ToHttpResult(resultMapper))
        .ExcludeFromDescription();

        endpoints.MapPost("api/v1/projecthook/subscribe", async (IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] JsonDocument data)
            => (await mediator.InvokeAsync<Result<WebHook>>(new WebHookMessages.SubscribeWebHook(data, 1))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .ExcludeFromDescription();

        endpoints.MapPost("api/v1/projecthook/unsubscribe", async (IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] JsonDocument data)
            => (await mediator.InvokeAsync<Result>(new WebHookMessages.UnsubscribeWebHook(data))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .AllowAnonymous()
        .ExcludeFromDescription();

        endpoints.MapGet("api/v1/projecthook/test", async (IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<object[]>>(new WebHookMessages.TestWebHook())).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .ExcludeFromDescription();

        endpoints.MapPost("api/v1/projecthook/test", async (IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<object[]>>(new WebHookMessages.TestWebHook())).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .ExcludeFromDescription();

        return endpoints;
    }

    private static HttpIResult? ValidateRequiredFields(NewWebHook webHook)
    {
        var errors = new Dictionary<string, string[]>();

        AddRequiredErrorIfNull(errors, nameof(webHook.OrganizationId), webHook.OrganizationId);
        AddRequiredErrorIfNull(errors, nameof(webHook.ProjectId), webHook.ProjectId);
        AddRequiredErrorIfNull(errors, nameof(webHook.Url), webHook.Url);
        AddRequiredErrorIfNull(errors, nameof(webHook.EventTypes), webHook.EventTypes);

        return errors.Count == 0
            ? null
            : global::Microsoft.AspNetCore.Http.Results.ValidationProblem(errors, statusCode: StatusCodes.Status400BadRequest);
    }

    private static void AddRequiredErrorIfNull(Dictionary<string, string[]> errors, string propertyName, object? value)
    {
        if (value is null)
            errors[propertyName.ToLowerUnderscoredWords()] = [$"The {propertyName} field is required."];
    }
}
