using Exceptionless.Core.Authorization;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Web.Api.Filters;
using Exceptionless.Web.Api.Infrastructure;
using Exceptionless.Web.Api.Results;
using Exceptionless.Web.Models;
using Exceptionless.Web.Utility;
using Exceptionless.Web.Utility.OpenApi;
using Foundatio.Mediator;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using HttpIResult = Microsoft.AspNetCore.Http.IResult;
using ProjectMessages = Exceptionless.Web.Api.Messages;

namespace Exceptionless.Web.Api.Endpoints;

public static class ProjectEndpoints
{
    public static IEndpointRouteBuilder MapProjectEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("api/v2")
            .AddEndpointFilter<AutoValidationEndpointFilter>()
            .WithTags("Project");

        group.MapGet("projects", async (HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? filter = null, string? sort = null, int page = 1, int limit = 10, string? mode = null)
            => (await mediator.InvokeAsync<Result<PagedResult<ViewProject>>>(new ProjectMessages.GetProjects(filter, sort, page, limit, mode, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ProjectsReadPolicy)
        .Produces<IReadOnlyCollection<ViewProject>>()
        .WithSummary("Get all")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["filter"] = "A filter that controls what data is returned from the server.",
                ["sort"] = "Controls the sort order that the data is returned in. In this example -created returns the results descending by the created date.",
                ["page"] = "The page parameter is used for pagination. This value must be greater than 0.",
                ["limit"] = "A limit on the number of objects to be returned. Limit can range between 1 and 100 items.",
                ["mode"] = "If no mode is set then the lightweight project object will be returned. If the mode is set to stats than the fully populated object will be returned.",
            }
        });

        group.MapGet("organizations/{organizationId:objectid}/projects", async (string organizationId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? filter = null, string? sort = null, int page = 1, int limit = 10, string? mode = null)
            => (await mediator.InvokeAsync<Result<PagedResult<ViewProject>>>(new ProjectMessages.GetProjectsByOrganization(organizationId, filter, sort, page, limit, mode, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ProjectsReadPolicy)
        .Produces<IReadOnlyCollection<ViewProject>>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Get all")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["organizationId"] = "The identifier of the organization.",
                ["filter"] = "A filter that controls what data is returned from the server.",
                ["sort"] = "Controls the sort order that the data is returned in. In this example -created returns the results descending by the created date.",
                ["page"] = "The page parameter is used for pagination. This value must be greater than 0.",
                ["limit"] = "A limit on the number of objects to be returned. Limit can range between 1 and 100 items.",
                ["mode"] = "If no mode is set then the lightweight project object will be returned. If the mode is set to stats than the fully populated object will be returned.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The organization could not be found.",
            }
        });

        group.MapGet("projects/{id:objectid}", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? mode = null)
            => (await mediator.InvokeAsync<Result<ViewProject>>(new ProjectMessages.GetProjectById(id, mode, httpContext))).ToHttpResult(resultMapper))
        .WithName("GetProjectById")
        .RequireAuthorization(AuthorizationRoles.ProjectsReadPolicy)
        .Produces<ViewProject>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Get by id")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
                ["mode"] = "If no mode is set then the lightweight project object will be returned. If the mode is set to stats than the fully populated object will be returned.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The project could not be found.",
            }
        });

        group.MapPost("projects", async (HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] NewProject project) =>
        {
            return (await mediator.InvokeAsync<Result<ViewProject>>(new ProjectMessages.CreateProject(project, httpContext))).ToHttpResult(resultMapper);
        })
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Accepts<NewProject>("application/json", "application/*+json")
        .Produces<ViewProject>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .WithSummary("Create")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyDescription = "The project.",
            ResponseDescriptions = new()
            {
                ["201"] = "Created",
                ["400"] = "An error occurred while creating the project.",
                ["409"] = "The project already exists.",
            }
        });

        group.MapPatch("projects/{id:objectid}", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] Delta<UpdateProject>? changes)
            => changes is null ? ApiValidation.MissingRequestBody() : (await mediator.InvokeAsync<Result<ViewProject>>(new ProjectMessages.UpdateProjectMessage(id, changes, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Accepts<Delta<UpdateProject>>("application/json", "application/*+json")
        .Produces<ViewProject>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .WithSummary("Update")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyRequired = true,
            RequestBodyDescription = "The changes",
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "An error occurred while updating the project.",
                ["404"] = "The project could not be found.",
            }
        });

        group.MapPut("projects/{id:objectid}", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] Delta<UpdateProject>? changes)
            => changes is null ? ApiValidation.MissingRequestBody() : (await mediator.InvokeAsync<Result<ViewProject>>(new ProjectMessages.UpdateProjectMessage(id, changes, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Accepts<Delta<UpdateProject>>("application/json", "application/*+json")
        .Produces<ViewProject>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .WithSummary("Update")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyRequired = true,
            RequestBodyDescription = "The changes",
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "An error occurred while updating the project.",
                ["404"] = "The project could not be found.",
            }
        });

        group.MapDelete("projects/{ids:objectids}", async (string ids, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<ModelActionResults>>(new ProjectMessages.DeleteProjects(ids.FromDelimitedString(), httpContext))).ToHttpResult(resultMapper))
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
                ["ids"] = "A comma-delimited list of project identifiers.",
            },
            ResponseDescriptions = new()
            {
                ["202"] = "Accepted",
                ["400"] = "One or more validation errors occurred.",
                ["404"] = "One or more projects were not found.",
                ["500"] = "An error occurred while deleting one or more projects.",
            }
        });

        endpoints.MapGet("api/v1/project/config", async (HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, int? v = null)
            => (await mediator.InvokeAsync<Result<object>>(new ProjectMessages.GetLegacyProjectConfig(v, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .WithTags("Project")
        .WithMetadata(new ObsoleteAttribute("Use GET /api/v2/projects/config"))
        .Produces<ClientConfiguration>()
        .Produces(StatusCodes.Status304NotModified)
        .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("projects/config", async (HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, int? v = null)
            => (await mediator.InvokeAsync<Result<object>>(new ProjectMessages.GetProjectConfig(null, v, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .Produces<ClientConfiguration>()
        .Produces(StatusCodes.Status304NotModified)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Get configuration settings")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["v"] = "The client configuration version.",
            },
            ResponseDescriptions = new()
            {
                ["304"] = "The client configuration version is the current version.",
                ["404"] = "The project could not be found.",
            }
        });

        group.MapGet("projects/{id:objectid}/config", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, int? v = null)
            => (await mediator.InvokeAsync<Result<object>>(new ProjectMessages.GetProjectConfig(id, v, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .Produces<ClientConfiguration>()
        .Produces(StatusCodes.Status304NotModified)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Get configuration settings")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
                ["v"] = "The client configuration version.",
            },
            ResponseDescriptions = new()
            {
                ["304"] = "The client configuration version is the current version.",
                ["404"] = "The project could not be found.",
            }
        });

        group.MapPost("projects/{id:objectid}/config", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] ValueFromBody<string> value, string? key = null)
            => (await mediator.InvokeAsync<Result>(new ProjectMessages.SetProjectConfig(id, key, value, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Accepts<ValueFromBody<string>>("application/json", "application/*+json")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Add configuration value")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyDescription = "The configuration value.",
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
                ["key"] = "The key name of the configuration object.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "Invalid configuration value.",
                ["404"] = "The project could not be found.",
            }
        });

        group.MapDelete("projects/{id:objectid}/config", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? key = null)
            => (await mediator.InvokeAsync<Result>(new ProjectMessages.DeleteProjectConfig(id, key, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Remove configuration value")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
                ["key"] = "The key name of the configuration object.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "Invalid key value.",
                ["404"] = "The project could not be found.",
            }
        });

        group.MapPost("projects/{id:objectid}/sample-data", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<WorkInProgressResult>>(new ProjectMessages.GenerateProjectSampleData(id, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces<WorkInProgressResult>(StatusCodes.Status202Accepted)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Generate sample project data")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
            },
            ResponseDescriptions = new()
            {
                ["202"] = "Accepted",
                ["404"] = "The project could not be found.",
            }
        });

        group.MapGet("projects/{id:objectid}/reset-data", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<WorkInProgressResult>>(new ProjectMessages.ResetProjectData(id, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces<WorkInProgressResult>(StatusCodes.Status202Accepted)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Reset project data")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
            },
            ResponseDescriptions = new()
            {
                ["202"] = "Accepted",
                ["404"] = "The project could not be found.",
            }
        });

        group.MapPost("projects/{id:objectid}/reset-data", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<WorkInProgressResult>>(new ProjectMessages.ResetProjectData(id, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces<WorkInProgressResult>(StatusCodes.Status202Accepted)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Reset project data")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
            },
            ResponseDescriptions = new()
            {
                ["202"] = "Accepted",
                ["404"] = "The project could not be found.",
            }
        });

        group.MapGet("projects/{id:objectid}/notifications", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<IDictionary<string, NotificationSettings>>>(new ProjectMessages.GetProjectNotificationSettings(id, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.GlobalAdminPolicy)
        .Produces<IDictionary<string, NotificationSettings>>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ExcludeFromDescription();

        group.MapGet("users/{userId:objectid}/projects/{id:objectid}/notifications", async (string id, string userId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<NotificationSettings>>(new ProjectMessages.GetProjectUserNotificationSettings(id, userId, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces<NotificationSettings>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Get user notification settings")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
                ["userId"] = "The identifier of the user.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The project could not be found.",
            }
        });

        group.MapGet("projects/{id:objectid}/{integration:minlength(1)}/notifications", async (string id, string integration, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<NotificationSettings>>(new ProjectMessages.GetProjectIntegrationNotificationSettings(id, integration, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces<NotificationSettings>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ExcludeFromDescription();

        group.MapPut("users/{userId:objectid}/projects/{id:objectid}/notifications", async (string id, string userId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper,
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] NotificationSettings? settings = null)
            => (await mediator.InvokeAsync<Result>(new ProjectMessages.SetProjectUserNotificationSettings(id, userId, settings, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Accepts<NotificationSettings>(true, "application/json", "application/*+json")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Set user notification settings")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyDescription = "The notification settings.",
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
                ["userId"] = "The identifier of the user.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The project could not be found.",
            }
        });

        group.MapPost("users/{userId:objectid}/projects/{id:objectid}/notifications", async (string id, string userId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper,
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] NotificationSettings? settings = null)
            => (await mediator.InvokeAsync<Result>(new ProjectMessages.SetProjectUserNotificationSettings(id, userId, settings, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Accepts<NotificationSettings>(true, "application/json", "application/*+json")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Set user notification settings")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyDescription = "The notification settings.",
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
                ["userId"] = "The identifier of the user.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The project could not be found.",
            }
        });

        group.MapPut("projects/{id:objectid}/{integration:minlength(1)}/notifications", async (string id, string integration, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper,
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] NotificationSettings? settings = null)
            => (await mediator.InvokeAsync<Result>(new ProjectMessages.SetProjectIntegrationNotificationSettings(id, integration, settings, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Accepts<NotificationSettings>(true, "application/json", "application/*+json")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status426UpgradeRequired)
        .WithSummary("Set an integrations notification settings")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyDescription = "The notification settings.",
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
                ["integration"] = "The identifier of the integration.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The project or integration could not be found.",
                ["426"] = "Please upgrade your plan to enable integrations.",
            }
        });

        group.MapPost("projects/{id:objectid}/{integration:minlength(1)}/notifications", async (string id, string integration, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper,
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] NotificationSettings? settings = null)
            => (await mediator.InvokeAsync<Result>(new ProjectMessages.SetProjectIntegrationNotificationSettings(id, integration, settings, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Accepts<NotificationSettings>(true, "application/json", "application/*+json")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status426UpgradeRequired)
        .WithSummary("Set an integrations notification settings")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyDescription = "The notification settings.",
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
                ["integration"] = "The identifier of the integration.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The project or integration could not be found.",
                ["426"] = "Please upgrade your plan to enable integrations.",
            }
        });

        group.MapDelete("users/{userId:objectid}/projects/{id:objectid}/notifications", async (string id, string userId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result>(new ProjectMessages.DeleteProjectNotificationSettings(id, userId, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Remove user notification settings")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
                ["userId"] = "The identifier of the user.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The project could not be found.",
            }
        });

        group.MapPut("projects/{id:objectid}/promotedtabs", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? name = null) =>
        {
            var contentTypeResult = ApiValidation.ValidateJsonContentType(httpContext.Request);
            if (contentTypeResult is not null)
                return contentTypeResult;

            return (await mediator.InvokeAsync<Result>(new ProjectMessages.PromoteProjectTab(id, name, httpContext))).ToHttpResult(resultMapper);
        })
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Promote tab")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
                ["name"] = "The tab name.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "Invalid tab name.",
                ["404"] = "The project could not be found.",
            }
        });

        group.MapPost("projects/{id:objectid}/promotedtabs", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? name = null) =>
        {
            var contentTypeResult = ApiValidation.ValidateJsonContentType(httpContext.Request);
            if (contentTypeResult is not null)
                return contentTypeResult;

            return (await mediator.InvokeAsync<Result>(new ProjectMessages.PromoteProjectTab(id, name, httpContext))).ToHttpResult(resultMapper);
        })
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Promote tab")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
                ["name"] = "The tab name.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "Invalid tab name.",
                ["404"] = "The project could not be found.",
            }
        });

        group.MapDelete("projects/{id:objectid}/promotedtabs", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? name = null)
            => (await mediator.InvokeAsync<Result>(new ProjectMessages.DemoteProjectTab(id, name, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Demote tab")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
                ["name"] = "The tab name.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "Invalid tab name.",
                ["404"] = "The project could not be found.",
            }
        });

        group.MapPost("projects/{id:objectid}/environments", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] NewProjectEnvironment? environment)
            => environment is null ? ApiValidation.MissingRequestBody() : (await mediator.InvokeAsync<Result<ProjectEnvironmentSettings>>(new ProjectMessages.AddProjectEnvironment(id, environment, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Accepts<NewProjectEnvironment>("application/json", "application/*+json")
        .Produces<ProjectEnvironmentSettings>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .WithSummary("Add environment")
        .WithDescription("Lists an environment on the project. Events are never changed, and a name that was being discarded is accepted from now on.")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyRequired = true,
            RequestBodyDescription = "The environment to list.",
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The project could not be found.",
                ["409"] = "The environment is already listed. Names are case-insensitive.",
                ["422"] = "The name is not a valid environment name, or the project already lists the maximum number of environments.",
            }
        });

        group.MapPatch("projects/{id:objectid}/environments", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] UpdateProjectEnvironment? changes, string? name = null)
            => changes is null ? ApiValidation.MissingRequestBody() : (await mediator.InvokeAsync<Result<ProjectEnvironmentSettings>>(new ProjectMessages.ChangeProjectEnvironment(id, name, changes, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Accepts<UpdateProjectEnvironment>("application/json", "application/*+json")
        .Produces<ProjectEnvironmentSettings>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .WithSummary("Update environment")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyRequired = true,
            RequestBodyDescription = "The changes.",
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
                ["name"] = "The environment name. Matching is case-insensitive.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The project or the listed environment could not be found.",
            }
        });

        group.MapDelete("projects/{id:objectid}/environments", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? name = null)
            => (await mediator.InvokeAsync<Result<ProjectEnvironmentSettings>>(new ProjectMessages.RemoveProjectEnvironment(id, name, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces<ProjectEnvironmentSettings>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Remove environment")
        .WithDescription("Removes an environment from the project's list. Events are never deleted.")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
                ["name"] = "The environment name. Matching is case-insensitive.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The project could not be found.",
            }
        });

        group.MapPut("projects/{id:objectid}/environments/settings", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] UpdateProjectEnvironmentSettings? settings)
            => settings is null ? ApiValidation.MissingRequestBody() : (await mediator.InvokeAsync<Result<ProjectEnvironmentSettings>>(new ProjectMessages.ChangeProjectEnvironmentSettings(id, settings, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Accepts<UpdateProjectEnvironmentSettings>("application/json", "application/*+json")
        .Produces<ProjectEnvironmentSettings>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Update environment settings")
        .WithDescription("Sets whether unlisted environments and events without an environment are discarded, and whether they send notifications. Omitted settings are unchanged.")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyRequired = true,
            RequestBodyDescription = "The settings to change.",
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The project could not be found.",
            }
        });

        group.MapGet("projects/{id:objectid}/stacking", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<ProjectStackingSettings>>(new ProjectMessages.GetProjectStackingSettings(id, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces<ProjectStackingSettings>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Get stacking settings")
        .WithDescription("Gets the stacking version the project groups events into stacks with, the versions it can use, the project's stacking rules, and the built-in rules it can turn off.")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The project could not be found.",
            }
        });

        group.MapPut("projects/{id:objectid}/stacking", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] UpdateProjectStackingSettings? settings)
            => settings is null ? ApiValidation.MissingRequestBody() : (await mediator.InvokeAsync<Result<ProjectStackingSettings>>(new ProjectMessages.ChangeProjectStackingSettings(id, settings, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Accepts<UpdateProjectStackingSettings>("application/json", "application/*+json")
        .Produces<ProjectStackingSettings>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity)
        .WithSummary("Change stacking settings")
        .WithDescription("Upgrades the stacking version, changes the project's stacking rules, turns built-in rules off or on, or a combination. The version can't be downgraded. An upgrade to platform-aware stacking adds a rule converted from the Common Methods setting; the User Namespaces setting keeps applying. After an upgrade, new errors go into new stacks that keep the previous stack's status, critical flag and references, and new stacks don't send new error notifications for a day. Rules apply to new events.")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyRequired = true,
            RequestBodyDescription = "The stacking version, rules and disabled built-in rules to use. Omitted settings are unchanged.",
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The project could not be found.",
                ["422"] = "The stacking version is not valid or is older than the project's version, or a stacking rule or disabled rule id is not valid.",
            }
        });

        group.MapGet("projects/{id:objectid}/stacking/preview", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, int? version = null)
            => (await mediator.InvokeAsync<Result<Exceptionless.Core.Stacking.StackingPreview>>(new ProjectMessages.PreviewProjectStackingVersion(id, version, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces<Exceptionless.Core.Stacking.StackingPreview>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity)
        .WithSummary("Preview a stacking version")
        .WithDescription("Restacks the project's most recent errors with a stacking version and reports how many stacks would be combined or divided, without changing anything.")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
                ["version"] = "The stacking version to preview. Defaults to the newest version.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The project could not be found.",
                ["422"] = "The stacking version is not valid or is older than the project's version.",
            }
        });

        group.MapPost("projects/{id:objectid}/stacking/test", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] TestStackingRules? request)
            => request is null ? ApiValidation.MissingRequestBody() : (await mediator.InvokeAsync<Result<Exceptionless.Core.Stacking.StackingPreview>>(new ProjectMessages.TestProjectStackingRules(id, request, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Accepts<TestStackingRules>("application/json", "application/*+json")
        .Produces<Exceptionless.Core.Stacking.StackingPreview>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity)
        .WithSummary("Test stacking rules")
        .WithDescription("Restacks the project's most recent errors with draft stacking rules and reports how many stacks would be combined or divided and how many errors each rule matched, without changing anything. A project on legacy stacking is tested with platform-aware stacking, which rules apply to.")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyRequired = true,
            RequestBodyDescription = "The draft rules and the built-in rules to turn off.",
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The project could not be found.",
                ["422"] = "A stacking rule or a disabled rule id is not valid.",
            }
        });

        group.MapGet("projects/{id:objectid}/environments/discarded", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<ProjectDiscardedEnvironments>>(new ProjectMessages.GetDiscardedProjectEnvironments(id, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces<ProjectDiscardedEnvironments>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Get discarded environments")
        .WithDescription("Gets the environment names that recently had events discarded because they are not listed, with the number of events discarded.")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
            },
            ResponseDescriptions = new()
            {
                ["404"] = "The project could not be found.",
            }
        });

        group.MapGet("organizations/{organizationId:objectid}/projects/check-name", async (string organizationId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? name = null, string? projectId = null)
            => (await mediator.InvokeAsync<Result>(new ProjectMessages.CheckProjectName(name, organizationId, projectId, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces(StatusCodes.Status201Created)
        .Produces(StatusCodes.Status204NoContent)
        .WithSummary("Check for unique name")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["name"] = "The project name to check.",
                ["organizationId"] = "The organization identifier that scopes the name check.",
                ["projectId"] = "The current project identifier to exclude from the uniqueness check.",
            },
            ResponseDescriptions = new()
            {
                ["201"] = "The project name is not available.",
                ["204"] = "The project name is available.",
            }
        });

        group.MapPost("projects/{id:objectid}/data", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] ValueFromBody<string> value, string? key = null)
            => (await mediator.InvokeAsync<Result>(new ProjectMessages.SetProjectData(id, key, value, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Accepts<ValueFromBody<string>>("application/json", "application/*+json")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Add custom data")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyDescription = "Any string value.",
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
                ["key"] = "The key name of the data object.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "Invalid key or value.",
                ["404"] = "The project could not be found.",
            }
        });

        group.MapDelete("projects/{id:objectid}/data", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? key = null)
            => (await mediator.InvokeAsync<Result>(new ProjectMessages.DeleteProjectData(id, key, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Remove custom data")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the project.",
                ["key"] = "The key name of the data object.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "Invalid key or value.",
                ["404"] = "The project could not be found.",
            }
        });

        group.MapPost("projects/{id:objectid}/slack", async (string id, string code, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper) =>
        {
            var contentTypeResult = ApiValidation.ValidateJsonContentType(httpContext.Request);
            if (contentTypeResult is not null)
                return contentTypeResult;

            return (await mediator.InvokeAsync<Result<object>>(new ProjectMessages.AddProjectSlack(id, code, httpContext))).ToHttpResult(resultMapper);
        })
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status304NotModified)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status426UpgradeRequired)
        .ExcludeFromDescription();

        group.MapDelete("projects/{id:objectid}/slack", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result>(new ProjectMessages.RemoveProjectSlack(id, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.UserPolicy)
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ExcludeFromDescription();

        return endpoints;
    }

}
