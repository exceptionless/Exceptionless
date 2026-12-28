using Exceptionless.Core.Authorization;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Seed;
using Exceptionless.Web.Api.Filters;
using Exceptionless.Web.Api.Infrastructure;
using Exceptionless.Web.Api.Results;
using Exceptionless.Web.Models;
using Exceptionless.Web.Utility;
using Exceptionless.Web.Utility.OpenApi;
using Foundatio.Mediator;
using Microsoft.AspNetCore.Mvc;
using HttpIResult = Microsoft.AspNetCore.Http.IResult;
using SavedViewMessages = Exceptionless.Web.Api.Messages;

namespace Exceptionless.Web.Api.Endpoints;

public static class SavedViewEndpoints
{
    public static IEndpointRouteBuilder MapSavedViewEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("api/v2")
            .RequireAuthorization(AuthorizationRoles.UserPolicy)
            .AddEndpointFilter<AutoValidationEndpointFilter>()
            .WithTags("SavedView");

        group.MapGet("organizations/{organizationId:objectid}/saved-views", async (string organizationId, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, int page = 1, int limit = 25)
            => (await mediator.InvokeAsync<Result<PagedResult<ViewSavedView>>>(new SavedViewMessages.GetSavedViewsByOrganization(organizationId, page, limit))).ToHttpResult(resultMapper))
        .Produces<IReadOnlyCollection<ViewSavedView>>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Get by organization")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["organizationId"] = "The identifier of the organization.",
                ["page"] = "The page parameter is used for pagination. This value must be greater than 0.",
                ["limit"] = "A limit on the number of objects to be returned. Limit can range between 1 and 100 items.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The organization could not be found.",
            }
        });

        group.MapGet("organizations/{organizationId:objectid}/saved-views/{viewType}", async (string organizationId, string viewType, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, int page = 1, int limit = 25)
            => (await mediator.InvokeAsync<Result<PagedResult<ViewSavedView>>>(new SavedViewMessages.GetSavedViewsByView(organizationId, viewType, page, limit))).ToHttpResult(resultMapper))
        .Produces<IReadOnlyCollection<ViewSavedView>>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Get by organization and view")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["organizationId"] = "The identifier of the organization.",
                ["viewType"] = "The dashboard view type (events, issues, stream).",
                ["page"] = "The page parameter is used for pagination. This value must be greater than 0.",
                ["limit"] = "A limit on the number of objects to be returned. Limit can range between 1 and 100 items.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The organization could not be found.",
            }
        });

        group.MapGet("saved-views/{id:objectid}", async (string id, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<ViewSavedView>>(new SavedViewMessages.GetSavedViewById(id))).ToHttpResult(resultMapper))
        .WithName("GetSavedViewById")
        .Produces<ViewSavedView>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Get by id")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the saved view.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The saved view could not be found.",
            }
        });

        group.MapPut("organizations/{organizationId:objectid}/saved-view-defaults/user", async (string organizationId, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper,
            [FromBody] UpdateSavedViewDefault savedViewDefault)
            => (await mediator.InvokeAsync<Result<UpdateSavedViewDefault>>(new SavedViewMessages.UpdateUserSavedViewDefault(organizationId, savedViewDefault))).ToHttpResult(resultMapper))
        .Accepts<UpdateSavedViewDefault>("application/json", "application/*+json")
        .Produces<UpdateSavedViewDefault>()
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .WithSummary("Update the current user's saved view default")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyDescription = "The personal saved view default. A null saved view identifier clears the preference.",
            RequestBodyRequired = true,
            ParameterDescriptions = new()
            {
                ["organizationId"] = "The identifier of the organization.",
            },
            ResponseDescriptions = new()
            {
                ["200"] = "The personal saved view default was updated.",
                ["409"] = "The saved view preferences could not be updated due to a concurrent request.",
                ["404"] = "The organization could not be found.",
                ["422"] = "The saved view is not accessible in this organization.",
            }
        });

        group.MapPut("organizations/{organizationId:objectid}/saved-view-order/{viewType}", async (string organizationId, string viewType,
            IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] UpdateSavedViewOrder savedViewOrder)
            => (await mediator.InvokeAsync<Result<UpdateSavedViewOrder>>(new SavedViewMessages.UpdateUserSavedViewOrder(organizationId, viewType, savedViewOrder))).ToHttpResult(resultMapper))
        .Accepts<UpdateSavedViewOrder>("application/json", "application/*+json")
        .Produces<UpdateSavedViewOrder>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .WithSummary("Update the current user's saved view order")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyDescription = "The ordered saved view identifiers for one dashboard section. An empty list resets the section to alphabetical order.",
            RequestBodyRequired = true,
            ParameterDescriptions = new()
            {
                ["organizationId"] = "The identifier of the organization.",
                ["viewType"] = "The dashboard view type (events, sessions, stacks, or stream).",
            },
            ResponseDescriptions = new()
            {
                ["200"] = "The personal saved view order was updated.",
                ["400"] = "The request body is malformed or omits the saved view identifiers.",
                ["409"] = "The saved view preferences could not be updated due to a concurrent request.",
                ["404"] = "The organization could not be found.",
                ["422"] = "The dashboard view type or saved view identifiers are invalid.",
            }
        });

        group.MapPut("organizations/{organizationId:objectid}/saved-view-defaults/organization", async (string organizationId, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper,
            [FromBody] UpdateSavedViewDefault savedViewDefault)
            => (await mediator.InvokeAsync<Result<UpdateSavedViewDefault>>(new SavedViewMessages.UpdateOrganizationSavedViewDefault(organizationId, savedViewDefault))).ToHttpResult(resultMapper))
        .Accepts<UpdateSavedViewDefault>("application/json", "application/*+json")
        .Produces<UpdateSavedViewDefault>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .WithSummary("Update the organization's saved view default")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyDescription = "The shared saved view default. A null saved view identifier clears the preference.",
            RequestBodyRequired = true,
            ParameterDescriptions = new()
            {
                ["organizationId"] = "The identifier of the organization.",
            },
            ResponseDescriptions = new()
            {
                ["200"] = "The organization saved view default was updated.",
                ["404"] = "The organization could not be found.",
                ["422"] = "The saved view is private or is not accessible in this organization.",
            }
        });

        group.MapPost("organizations/{organizationId:objectid}/saved-views", async (string organizationId, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper,
            [FromBody] NewSavedView savedView) =>
        {
            return (await mediator.InvokeAsync<Result<ViewSavedView>>(new SavedViewMessages.CreateSavedView(organizationId, savedView))).ToHttpResult(resultMapper);
        })
        .Accepts<NewSavedView>("application/json", "application/*+json")
        .Produces<ViewSavedView>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .WithSummary("Create")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyDescription = "The saved view.",
            ParameterDescriptions = new()
            {
                ["organizationId"] = "The identifier of the organization.",
            },
            ResponseDescriptions = new()
            {
                ["201"] = "Created",
                ["400"] = "An error occurred while creating the saved view.",
                ["409"] = "The saved view already exists.",
            }
        });

        group.MapPost("organizations/{organizationId:objectid}/saved-views/predefined", async (string organizationId, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<IReadOnlyCollection<ViewSavedView>>>(new SavedViewMessages.CreatePredefinedSavedViews(organizationId))).ToHttpResult(resultMapper))
        .Produces<IReadOnlyCollection<ViewSavedView>>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Create or update predefined saved views")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["organizationId"] = "The identifier of the organization.",
            },
            ResponseDescriptions = new()
            {
                ["200"] = "The predefined saved views were created or updated.",
                ["404"] = "The organization could not be found.",
            }
        });

        group.MapGet("saved-views/predefined", async (IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<IReadOnlyCollection<PredefinedSavedViewDefinition>>>(new SavedViewMessages.GetPredefinedSavedViews())).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.GlobalAdminPolicy)
        .Produces<IReadOnlyCollection<PredefinedSavedViewDefinition>>()
        .WithSummary("Get global predefined saved views as seed JSON")
        .WithMetadata(new EndpointDocumentation
        {
            ResponseDescriptions = new()
            {
                ["200"] = "The current predefined saved views.",
            }
        });

        group.MapGet("organizations/{organizationId:objectid}/saved-views/export", async (string organizationId, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<IReadOnlyCollection<PredefinedSavedViewDefinition>>>(new SavedViewMessages.ExportOrganizationSavedViews(organizationId))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.GlobalAdminPolicy)
        .Produces<IReadOnlyCollection<PredefinedSavedViewDefinition>>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Get an organization's saved views exported as predefined definitions")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["organizationId"] = "The identifier of the organization to export from.",
            },
            ResponseDescriptions = new()
            {
                ["200"] = "The organization's saved views as predefined definitions.",
                ["404"] = "The organization could not be found.",
            }
        });

        group.MapPut("saved-views/predefined", async (IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] IReadOnlyCollection<PredefinedSavedViewDefinition> definitions)
            => (await mediator.InvokeAsync<Result<IReadOnlyCollection<PredefinedSavedViewDefinition>>>(new SavedViewMessages.ReplacePredefinedSavedViews(definitions))).ToHttpResult(resultMapper))
        .Accepts<IReadOnlyCollection<PredefinedSavedViewDefinition>>("application/json", "application/*+json", "application/octet-stream", "text/json", "text/plain")
        .RequireAuthorization(AuthorizationRoles.GlobalAdminPolicy)
        .Produces<IReadOnlyCollection<PredefinedSavedViewDefinition>>()
        .WithSummary("Replace all predefined saved views with the provided definitions")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyDescription = "The full set of predefined saved view definitions.",
            ResponseDescriptions = new()
            {
                ["200"] = "The predefined saved views were replaced.",
            }
        });

        group.MapPost("saved-views/predefined/force-update", async (IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<WorkInProgressResult>>(new SavedViewMessages.ForceUpdatePredefinedSavedViews())).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.GlobalAdminPolicy)
        .Produces<WorkInProgressResult>(StatusCodes.Status202Accepted)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .WithSummary("Force update organization saved views that match a predefined saved view key")
        .WithMetadata(new EndpointDocumentation
        {
            ResponseDescriptions = new()
            {
                ["202"] = "The predefined saved view force update was queued.",
                ["422"] = "The predefined saved view definitions contain duplicate keys.",
            }
        });

        group.MapPost("saved-views/{id:objectid}/predefined", async (string id, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<ViewSavedView>>(new SavedViewMessages.PromoteToPredefinedSavedView(id))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.GlobalAdminPolicy)
        .Produces<ViewSavedView>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Save a saved view as a global predefined saved view")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the saved view to promote.",
            },
            ResponseDescriptions = new()
            {
                ["200"] = "The predefined saved view was created or updated.",
                ["404"] = "The saved view could not be found.",
            }
        });

        group.MapDelete("saved-views/{id:objectid}/predefined", async (string id, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result>(new SavedViewMessages.DeletePredefinedSavedView(id))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.GlobalAdminPolicy)
        .Produces(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Delete a global predefined saved view")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the saved view whose predefined saved view should be deleted.",
            },
            ResponseDescriptions = new()
            {
                ["204"] = "The predefined saved view was deleted.",
                ["404"] = "The saved view could not be found.",
            }
        });

        group.MapPatch("saved-views/{id:objectid}", async (string id, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] Delta<UpdateSavedView>? changes)
            => changes is null ? ApiValidation.MissingRequestBody() : (await mediator.InvokeAsync<Result<ViewSavedView>>(new SavedViewMessages.UpdateSavedViewMessage(id, changes))).ToHttpResult(resultMapper))
        .Accepts<Delta<UpdateSavedView>>(false, "application/json", "application/*+json")
        .Produces<ViewSavedView>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .WithSummary("Update")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyDescription = "The changes",
            RequestBodyRequired = true,
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the saved view.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "An error occurred while updating the saved view.",
                ["404"] = "The saved view could not be found.",
            }
        });

        group.MapPut("saved-views/{id:objectid}", async (string id, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] Delta<UpdateSavedView>? changes)
            => changes is null ? ApiValidation.MissingRequestBody() : (await mediator.InvokeAsync<Result<ViewSavedView>>(new SavedViewMessages.UpdateSavedViewMessage(id, changes))).ToHttpResult(resultMapper))
        .Accepts<Delta<UpdateSavedView>>(false, "application/json", "application/*+json")
        .Produces<ViewSavedView>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .WithSummary("Update")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyDescription = "The changes",
            RequestBodyRequired = true,
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the saved view.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "An error occurred while updating the saved view.",
                ["404"] = "The saved view could not be found.",
            }
        });

        group.MapDelete("saved-views/{ids:objectids}", async (string ids, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<ModelActionResults>>(new SavedViewMessages.DeleteSavedViews(ids.FromDelimitedString()))).ToHttpResult(resultMapper))
        .Produces<WorkInProgressResult>(StatusCodes.Status202Accepted)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status500InternalServerError)
        .WithSummary("Remove")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["ids"] = "A comma-delimited list of saved view identifiers.",
            },
            ResponseDescriptions = new()
            {
                ["202"] = "Accepted",
                ["400"] = "One or more validation errors occurred.",
                ["404"] = "One or more saved views were not found.",
                ["500"] = "An error occurred while deleting one or more saved views.",
            }
        });

        return endpoints;
    }
}
