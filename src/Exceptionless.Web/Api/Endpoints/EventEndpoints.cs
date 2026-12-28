using Exceptionless.Core.Authorization;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Web.Api.Filters;
using Exceptionless.Web.Api.Infrastructure;
using Exceptionless.Web.Api.Messages;
using Exceptionless.Web.Api.Results;
using Exceptionless.Web.Extensions;
using Exceptionless.Web.Models;
using Exceptionless.Web.Utility;
using Exceptionless.Web.Utility.OpenApi;
using Foundatio.Mediator;
using Foundatio.Repositories.Models;
using Microsoft.AspNetCore.Mvc;
using HttpIResult = Microsoft.AspNetCore.Http.IResult;
using HttpResults = Microsoft.AspNetCore.Http.Results;

namespace Exceptionless.Web.Api.Endpoints;

public static class EventEndpoints
{
    public static IEndpointRouteBuilder MapEventEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("api/v2")
            .AddEndpointFilter<AutoValidationEndpointFilter>()
            .WithTags("Event");

        // Count
        group.MapGet("events/count", async (HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? filter = null, string? aggregations = null, string? time = null, string? offset = null, string? mode = null)
            => (await mediator.InvokeAsync<Result<CountResult>>(new GetEventCount(filter, aggregations, time, offset, mode, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.EventsReadPolicy)
        .Produces<CountResult>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status426UpgradeRequired)
        .WithSummary("Count")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["filter"] = "A filter that controls what data is returned from the server.",
                ["aggregations"] = "A list of values you want returned. Example: avg:value cardinality:value sum:users max:value min:value",
                ["time"] = "The time filter that limits the data being returned to a specific date range.",
                ["offset"] = "The time offset in minutes that controls what data is returned based on the time filter. This is used for time zone support.",
                ["mode"] = "If no mode is set then the whole event object will be returned. If the mode is set to summary than a lightweight object will be returned.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "Invalid filter.",
                ["426"] = ApiFilterPolicy.PremiumSearchUpgradeMessage,
            }
        });

        group.MapGet("organizations/{organizationId:objectid}/events/count", async (string organizationId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? filter = null, string? aggregations = null, string? time = null, string? offset = null, string? mode = null)
            => (await mediator.InvokeAsync<Result<CountResult>>(new GetEventCountByOrganization(organizationId, filter, aggregations, time, offset, mode, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.EventsReadPolicy)
        .Produces<CountResult>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status426UpgradeRequired)
        .WithSummary("Count by organization")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["organizationId"] = "The identifier of the organization.",
                ["filter"] = "A filter that controls what data is returned from the server.",
                ["aggregations"] = "A list of values you want returned. Example: avg:value cardinality:value sum:users max:value min:value",
                ["time"] = "The time filter that limits the data being returned to a specific date range.",
                ["offset"] = "The time offset in minutes that controls what data is returned based on the time filter. This is used for time zone support.",
                ["mode"] = "If no mode is set then the whole event object will be returned. If the mode is set to summary than a lightweight object will be returned.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "Invalid filter.",
                ["426"] = ApiFilterPolicy.SuspendedOrPremiumSearchUpgradeDescription,
            }
        });

        group.MapGet("projects/{projectId:objectid}/events/count", async (string projectId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? filter = null, string? aggregations = null, string? time = null, string? offset = null, string? mode = null)
            => (await mediator.InvokeAsync<Result<CountResult>>(new GetEventCountByProject(projectId, filter, aggregations, time, offset, mode, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.EventsReadPolicy)
        .Produces<CountResult>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status426UpgradeRequired)
        .WithSummary("Count by project")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["projectId"] = "The identifier of the project.",
                ["filter"] = "A filter that controls what data is returned from the server.",
                ["aggregations"] = "A list of values you want returned. Example: avg:value cardinality:value sum:users max:value min:value",
                ["time"] = "The time filter that limits the data being returned to a specific date range.",
                ["offset"] = "The time offset in minutes that controls what data is returned based on the time filter. This is used for time zone support.",
                ["mode"] = "If mode is set to stack_new, then additional filters will be added.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "Invalid filter.",
                ["426"] = ApiFilterPolicy.SuspendedOrPremiumSearchUpgradeDescription,
            }
        });

        // Get by id
        group.MapGet("events/{id:objectid}", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromQuery(Name = "expected_stack_id")] string? expectedStackId = null, string? time = null, string? offset = null)
            => (await mediator.InvokeAsync<Result<PersistentEvent>>(new GetEventById(id, expectedStackId, time, offset, httpContext))).ToHttpResult(resultMapper))
        .WithName("GetPersistentEventById")
        .RequireAuthorization(AuthorizationRoles.EventsReadPolicy)
        .Produces<PersistentEvent>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status426UpgradeRequired)
        .WithSummary("Get by id")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The identifier of the event.",
                ["expected_stack_id"] = "Optional stack identifier that the event must belong to.",
                ["time"] = "The time filter that limits the data being returned to a specific date range.",
                ["offset"] = "The time offset in minutes that controls what data is returned based on the time filter. This is used for time zone support.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "The event does not belong to the expected stack.",
                ["404"] = "The event occurrence could not be found.",
                ["426"] = "Unable to view event occurrence due to plan limits.",
            }
        });

        // Get all
        group.MapGet("events", async (HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? filter = null, string? sort = null, string? time = null, string? offset = null, string? mode = null, int? page = null, int limit = 10, string? before = null, string? after = null, string? include = null)
            => (await mediator.InvokeAsync<Result<PagedResult<object>>>(new GetAllEvents(filter, sort, time, offset, mode, page, limit, before, after, include, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.EventsReadPolicy)
        .Produces<IReadOnlyCollection<PersistentEvent>>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status426UpgradeRequired)
        .WithSummary("Get all")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["filter"] = "A filter that controls what data is returned from the server.",
                ["sort"] = "Controls the sort order that the data is returned in. In this example -date returns the results descending by date.",
                ["time"] = "The time filter that limits the data being returned to a specific date range.",
                ["offset"] = "The time offset in minutes that controls what data is returned based on the time filter. This is used for time zone support.",
                ["mode"] = "If no mode is set then the whole event object will be returned. If the mode is set to summary than a lightweight object will be returned.",
                ["page"] = "The page parameter is used for pagination. This value must be greater than 0.",
                ["limit"] = "A limit on the number of objects to be returned. Limit can range between 1 and 100 items.",
                ["before"] = "The before parameter is a cursor used for pagination and defines your place in the list of results.",
                ["after"] = "The after parameter is a cursor used for pagination and defines your place in the list of results.",
                ["include"] = "Optional response metadata to include. Specify total to include the total result count in response headers.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "Invalid filter.",
                ["426"] = ApiFilterPolicy.PremiumSearchUpgradeMessage,
            }
        });

        // Get by organization
        group.MapGet("organizations/{organizationId:objectid}/events", async (string organizationId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? filter = null, string? sort = null, string? time = null, string? offset = null, string? mode = null, int? page = null, int limit = 10, string? before = null, string? after = null, string? include = null)
            => (await mediator.InvokeAsync<Result<PagedResult<object>>>(new GetEventsByOrganization(organizationId, filter, sort, time, offset, mode, page, limit, before, after, include, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.EventsReadPolicy)
        .Produces<IReadOnlyCollection<PersistentEvent>>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status426UpgradeRequired)
        .WithSummary("Get by organization")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["organizationId"] = "The identifier of the organization.",
                ["filter"] = "A filter that controls what data is returned from the server.",
                ["sort"] = "Controls the sort order that the data is returned in. In this example -date returns the results descending by date.",
                ["time"] = "The time filter that limits the data being returned to a specific date range.",
                ["offset"] = "The time offset in minutes that controls what data is returned based on the time filter. This is used for time zone support.",
                ["mode"] = "If no mode is set then the whole event object will be returned. If the mode is set to summary than a lightweight object will be returned.",
                ["page"] = "The page parameter is used for pagination. This value must be greater than 0.",
                ["limit"] = "A limit on the number of objects to be returned. Limit can range between 1 and 100 items.",
                ["before"] = "The before parameter is a cursor used for pagination and defines your place in the list of results.",
                ["after"] = "The after parameter is a cursor used for pagination and defines your place in the list of results.",
                ["include"] = "Optional response metadata to include. Specify total to include the total result count in response headers.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "Invalid filter.",
                ["404"] = "The organization could not be found.",
                ["426"] = ApiFilterPolicy.SuspendedOrPremiumSearchUpgradeDescription,
            }
        });

        // Get by project
        group.MapGet("projects/{projectId:objectid}/events", async (string projectId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? filter = null, string? sort = null, string? time = null, string? offset = null, string? mode = null, int? page = null, int limit = 10, string? before = null, string? after = null, string? include = null)
            => (await mediator.InvokeAsync<Result<PagedResult<object>>>(new GetEventsByProject(projectId, filter, sort, time, offset, mode, page, limit, before, after, include, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.EventsReadPolicy)
        .Produces<IReadOnlyCollection<PersistentEvent>>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status426UpgradeRequired)
        .WithSummary("Get by project")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["projectId"] = "The identifier of the project.",
                ["filter"] = "A filter that controls what data is returned from the server.",
                ["sort"] = "Controls the sort order that the data is returned in. In this example -date returns the results descending by date.",
                ["time"] = "The time filter that limits the data being returned to a specific date range.",
                ["offset"] = "The time offset in minutes that controls what data is returned based on the time filter. This is used for time zone support.",
                ["mode"] = "If no mode is set then the whole event object will be returned. If the mode is set to summary than a lightweight object will be returned.",
                ["page"] = "The page parameter is used for pagination. This value must be greater than 0.",
                ["limit"] = "A limit on the number of objects to be returned. Limit can range between 1 and 100 items.",
                ["before"] = "The before parameter is a cursor used for pagination and defines your place in the list of results.",
                ["after"] = "The after parameter is a cursor used for pagination and defines your place in the list of results.",
                ["include"] = "Optional response metadata to include. Specify total to include the total result count in response headers.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "Invalid filter.",
                ["404"] = "The project could not be found.",
                ["426"] = ApiFilterPolicy.SuspendedOrPremiumSearchUpgradeDescription,
            }
        });

        // Get by stack
        group.MapGet("stacks/{stackId:objectid}/events", async (string stackId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? filter = null, string? sort = null, string? time = null, string? offset = null, string? mode = null, int? page = null, int limit = 10, string? before = null, string? after = null, string? include = null)
            => (await mediator.InvokeAsync<Result<PagedResult<object>>>(new GetEventsByStack(stackId, filter, sort, time, offset, mode, page, limit, before, after, include, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.EventsReadPolicy)
        .Produces<IReadOnlyCollection<PersistentEvent>>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status426UpgradeRequired)
        .WithSummary("Get by stack")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["stackId"] = "The identifier of the stack.",
                ["filter"] = "A filter that controls what data is returned from the server.",
                ["sort"] = "Controls the sort order that the data is returned in. In this example -date returns the results descending by date.",
                ["time"] = "The time filter that limits the data being returned to a specific date range.",
                ["offset"] = "The time offset in minutes that controls what data is returned based on the time filter. This is used for time zone support.",
                ["mode"] = "If no mode is set then the whole event object will be returned. If the mode is set to summary than a lightweight object will be returned.",
                ["page"] = "The page parameter is used for pagination. This value must be greater than 0.",
                ["limit"] = "A limit on the number of objects to be returned. Limit can range between 1 and 100 items.",
                ["before"] = "The before parameter is a cursor used for pagination and defines your place in the list of results.",
                ["after"] = "The after parameter is a cursor used for pagination and defines your place in the list of results.",
                ["include"] = "Optional response metadata to include. Specify total to include the total result count in response headers.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "Invalid filter.",
                ["404"] = "The stack could not be found.",
                ["426"] = ApiFilterPolicy.SuspendedOrPremiumSearchUpgradeDescription,
            }
        });

        // Get by reference id
        group.MapGet("events/by-ref/{referenceId:identifier}", async (string referenceId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? offset = null, string? mode = null, int? page = null, int limit = 10, string? before = null, string? after = null, string? include = null)
            => (await mediator.InvokeAsync<Result<PagedResult<object>>>(new GetEventsByReferenceId(referenceId, offset, mode, page, limit, before, after, include, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.EventsReadPolicy)
        .Produces<IReadOnlyCollection<PersistentEvent>>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status426UpgradeRequired)
        .WithSummary("Get by reference id")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["referenceId"] = "An identifier used that references an event instance.",
                ["offset"] = "The time offset in minutes that controls what data is returned based on the time filter. This is used for time zone support.",
                ["mode"] = "If no mode is set then the whole event object will be returned. If the mode is set to summary than a lightweight object will be returned.",
                ["page"] = "The page parameter is used for pagination. This value must be greater than 0.",
                ["limit"] = "A limit on the number of objects to be returned. Limit can range between 1 and 100 items.",
                ["before"] = "The before parameter is a cursor used for pagination and defines your place in the list of results.",
                ["after"] = "The after parameter is a cursor used for pagination and defines your place in the list of results.",
                ["include"] = "Optional response metadata to include. Specify total to include the total result count in response headers.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "Invalid filter.",
                ["426"] = "Unable to view event occurrences for the suspended organization.",
            }
        });

        // Get by reference id + project
        group.MapGet("projects/{projectId:objectid}/events/by-ref/{referenceId:identifier}", async (string referenceId, string projectId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? offset = null, string? mode = null, int? page = null, int limit = 10, string? before = null, string? after = null, string? include = null)
            => (await mediator.InvokeAsync<Result<PagedResult<object>>>(new GetEventsByReferenceIdAndProject(referenceId, projectId, offset, mode, page, limit, before, after, include, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.EventsReadPolicy)
        .Produces<IReadOnlyCollection<PersistentEvent>>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status426UpgradeRequired)
        .WithSummary("Get by reference id")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["referenceId"] = "An identifier used that references an event instance.",
                ["projectId"] = "The identifier of the project.",
                ["offset"] = "The time offset in minutes that controls what data is returned based on the time filter. This is used for time zone support.",
                ["mode"] = "If no mode is set then the whole event object will be returned. If the mode is set to summary than a lightweight object will be returned.",
                ["page"] = "The page parameter is used for pagination. This value must be greater than 0.",
                ["limit"] = "A limit on the number of objects to be returned. Limit can range between 1 and 100 items.",
                ["before"] = "The before parameter is a cursor used for pagination and defines your place in the list of results.",
                ["after"] = "The after parameter is a cursor used for pagination and defines your place in the list of results.",
                ["include"] = "Optional response metadata to include. Specify total to include the total result count in response headers.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "Invalid filter.",
                ["404"] = "The project could not be found.",
                ["426"] = "Unable to view event occurrences for the suspended organization.",
            }
        });

        // Sessions by session id
        group.MapGet("events/sessions/{sessionId:identifier}", async (string sessionId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? filter = null, string? sort = null, string? time = null, string? offset = null, string? mode = null, int? page = null, int limit = 10, string? before = null, string? after = null, string? include = null)
            => (await mediator.InvokeAsync<Result<PagedResult<object>>>(new GetEventsBySessionId(sessionId, filter, sort, time, offset, mode, page, limit, before, after, include, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.EventsReadPolicy)
        .Produces<IReadOnlyCollection<PersistentEvent>>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status426UpgradeRequired)
        .WithSummary("Get a list of all sessions or events by a session id")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["sessionId"] = "An identifier that represents a session of events.",
                ["filter"] = "A filter that controls what data is returned from the server.",
                ["sort"] = "Controls the sort order that the data is returned in. In this example -date returns the results descending by date.",
                ["time"] = "The time filter that limits the data being returned to a specific date range.",
                ["offset"] = "The time offset in minutes that controls what data is returned based on the time filter. This is used for time zone support.",
                ["mode"] = "If no mode is set then the whole event object will be returned. If the mode is set to summary than a lightweight object will be returned.",
                ["page"] = "The page parameter is used for pagination. This value must be greater than 0.",
                ["limit"] = "A limit on the number of objects to be returned. Limit can range between 1 and 100 items.",
                ["before"] = "The before parameter is a cursor used for pagination and defines your place in the list of results.",
                ["after"] = "The after parameter is a cursor used for pagination and defines your place in the list of results.",
                ["include"] = "Optional response metadata to include. Specify total to include the total result count in response headers.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "Invalid filter.",
                ["426"] = ApiFilterPolicy.PremiumSessionUpgradeMessage,
            }
        });

        // Sessions by session id + project
        group.MapGet("projects/{projectId:objectid}/events/sessions/{sessionId:identifier}", async (string sessionId, string projectId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? filter = null, string? sort = null, string? time = null, string? offset = null, string? mode = null, int? page = null, int limit = 10, string? before = null, string? after = null, string? include = null)
            => (await mediator.InvokeAsync<Result<PagedResult<object>>>(new GetEventsBySessionIdAndProject(sessionId, projectId, filter, sort, time, offset, mode, page, limit, before, after, include, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.EventsReadPolicy)
        .Produces<IReadOnlyCollection<PersistentEvent>>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status426UpgradeRequired)
        .WithSummary("Get a list of by a session id")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["sessionId"] = "An identifier that represents a session of events.",
                ["projectId"] = "The identifier of the project.",
                ["filter"] = "A filter that controls what data is returned from the server.",
                ["sort"] = "Controls the sort order that the data is returned in. In this example -date returns the results descending by date.",
                ["time"] = "The time filter that limits the data being returned to a specific date range.",
                ["offset"] = "The time offset in minutes that controls what data is returned based on the time filter. This is used for time zone support.",
                ["mode"] = "If no mode is set then the whole event object will be returned. If the mode is set to summary than a lightweight object will be returned.",
                ["page"] = "The page parameter is used for pagination. This value must be greater than 0.",
                ["limit"] = "A limit on the number of objects to be returned. Limit can range between 1 and 100 items.",
                ["before"] = "The before parameter is a cursor used for pagination and defines your place in the list of results.",
                ["after"] = "The after parameter is a cursor used for pagination and defines your place in the list of results.",
                ["include"] = "Optional response metadata to include. Specify total to include the total result count in response headers.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "Invalid filter.",
                ["404"] = "The project could not be found.",
                ["426"] = ApiFilterPolicy.SuspendedOrPremiumSessionUpgradeDescription,
            }
        });

        // All sessions
        group.MapGet("events/sessions", async (HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? filter = null, string? sort = null, string? time = null, string? offset = null, string? mode = null, int? page = null, int limit = 10, string? before = null, string? after = null, string? include = null)
            => (await mediator.InvokeAsync<Result<PagedResult<object>>>(new GetSessions(filter, sort, time, offset, mode, page, limit, before, after, include, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.EventsReadPolicy)
        .Produces<IReadOnlyCollection<PersistentEvent>>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status426UpgradeRequired)
        .WithSummary("Get a list of all sessions")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["filter"] = "A filter that controls what data is returned from the server.",
                ["sort"] = "Controls the sort order that the data is returned in. In this example -date returns the results descending by date.",
                ["time"] = "The time filter that limits the data being returned to a specific date range.",
                ["offset"] = "The time offset in minutes that controls what data is returned based on the time filter. This is used for time zone support.",
                ["mode"] = "If no mode is set then the whole event object will be returned. If the mode is set to summary than a lightweight object will be returned.",
                ["page"] = "The page parameter is used for pagination. This value must be greater than 0.",
                ["limit"] = "A limit on the number of objects to be returned. Limit can range between 1 and 100 items.",
                ["before"] = "The before parameter is a cursor used for pagination and defines your place in the list of results.",
                ["after"] = "The after parameter is a cursor used for pagination and defines your place in the list of results.",
                ["include"] = "Optional response metadata to include. Specify total to include the total result count in response headers.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "Invalid filter.",
                ["426"] = ApiFilterPolicy.PremiumSessionUpgradeMessage,
            }
        });

        // Sessions by organization
        group.MapGet("organizations/{organizationId:objectid}/events/sessions", async (string organizationId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? filter = null, string? sort = null, string? time = null, string? offset = null, string? mode = null, int? page = null, int limit = 10, string? before = null, string? after = null, string? include = null)
            => (await mediator.InvokeAsync<Result<PagedResult<object>>>(new GetSessionsByOrganization(organizationId, filter, sort, time, offset, mode, page, limit, before, after, include, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.EventsReadPolicy)
        .Produces<IReadOnlyCollection<PersistentEvent>>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status426UpgradeRequired)
        .WithSummary("Get a list of all sessions")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["organizationId"] = "The identifier of the organization.",
                ["filter"] = "A filter that controls what data is returned from the server.",
                ["sort"] = "Controls the sort order that the data is returned in. In this example -date returns the results descending by date.",
                ["time"] = "The time filter that limits the data being returned to a specific date range.",
                ["offset"] = "The time offset in minutes that controls what data is returned based on the time filter. This is used for time zone support.",
                ["mode"] = "If no mode is set then the whole event object will be returned. If the mode is set to summary than a lightweight object will be returned.",
                ["page"] = "The page parameter is used for pagination. This value must be greater than 0.",
                ["limit"] = "A limit on the number of objects to be returned. Limit can range between 1 and 100 items.",
                ["before"] = "The before parameter is a cursor used for pagination and defines your place in the list of results.",
                ["after"] = "The after parameter is a cursor used for pagination and defines your place in the list of results.",
                ["include"] = "Optional response metadata to include. Specify total to include the total result count in response headers.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "Invalid filter.",
                ["404"] = "The organization could not be found.",
                ["426"] = ApiFilterPolicy.SuspendedOrPremiumSessionUpgradeDescription,
            }
        });

        // Sessions by project
        group.MapGet("projects/{projectId:objectid}/events/sessions", async (string projectId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? filter = null, string? sort = null, string? time = null, string? offset = null, string? mode = null, int? page = null, int limit = 10, string? before = null, string? after = null, string? include = null)
            => (await mediator.InvokeAsync<Result<PagedResult<object>>>(new GetSessionsByProject(projectId, filter, sort, time, offset, mode, page, limit, before, after, include, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.EventsReadPolicy)
        .Produces<IReadOnlyCollection<PersistentEvent>>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status426UpgradeRequired)
        .WithSummary("Get a list of all sessions")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["projectId"] = "The identifier of the project.",
                ["filter"] = "A filter that controls what data is returned from the server.",
                ["sort"] = "Controls the sort order that the data is returned in. In this example -date returns the results descending by date.",
                ["time"] = "The time filter that limits the data being returned to a specific date range.",
                ["offset"] = "The time offset in minutes that controls what data is returned based on the time filter. This is used for time zone support.",
                ["mode"] = "If no mode is set then the whole event object will be returned. If the mode is set to summary than a lightweight object will be returned.",
                ["page"] = "The page parameter is used for pagination. This value must be greater than 0.",
                ["limit"] = "A limit on the number of objects to be returned. Limit can range between 1 and 100 items.",
                ["before"] = "The before parameter is a cursor used for pagination and defines your place in the list of results.",
                ["after"] = "The after parameter is a cursor used for pagination and defines your place in the list of results.",
                ["include"] = "Optional response metadata to include. Specify total to include the total result count in response headers.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "Invalid filter.",
                ["404"] = "The project could not be found.",
                ["426"] = ApiFilterPolicy.SuspendedOrPremiumSessionUpgradeDescription,
            }
        });

        // User description
        group.MapPost("events/by-ref/{referenceId:identifier}/user-description", async (string referenceId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] UserDescription description, string? projectId = null)
            => (await mediator.InvokeAsync<Result>(new SetEventUserDescription(referenceId, description, projectId, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .AddEndpointFilter<ConfigurationResponseEndpointFilter>()
        .Accepts<UserDescription>("application/json", "application/*+json")
        .Produces(StatusCodes.Status202Accepted)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Set user description")
        .WithDescription("You can also save an end users contact information and a description of the event. This is really useful for error events as a user can specify reproduction steps in the description.")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyDescription = "The user description.",
            ParameterDescriptions = new()
            {
                ["referenceId"] = "An identifier used that references an event instance.",
            },
            ResponseDescriptions = new()
            {
                ["202"] = "Accepted",
                ["400"] = "Description must be specified.",
                ["404"] = "The event occurrence with the specified reference id could not be found.",
            }
        });

        group.MapPost("projects/{projectId:objectid}/events/by-ref/{referenceId:identifier}/user-description", async (string referenceId, string projectId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] UserDescription description)
            => (await mediator.InvokeAsync<Result>(new SetEventUserDescription(referenceId, description, projectId, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .AddEndpointFilter<ConfigurationResponseEndpointFilter>()
        .Accepts<UserDescription>("application/json", "application/*+json")
        .Produces(StatusCodes.Status202Accepted)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Set user description")
        .WithDescription("You can also save an end users contact information and a description of the event. This is really useful for error events as a user can specify reproduction steps in the description.")
        .WithMetadata(new EndpointDocumentation
        {
            RequestBodyDescription = "The user description.",
            ParameterDescriptions = new()
            {
                ["referenceId"] = "An identifier used that references an event instance.",
                ["projectId"] = "The identifier of the project.",
            },
            ResponseDescriptions = new()
            {
                ["202"] = "Accepted",
                ["400"] = "Description must be specified.",
                ["404"] = "The event occurrence with the specified reference id could not be found.",
            }
        });

        // Legacy patch (v1)
        endpoints.MapPatch("api/v1/error/{id:objectid}", async (string id, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, [FromBody] Delta<UpdateEvent>? changes)
            => changes is null ? HttpResults.Ok() : (await mediator.InvokeAsync<Result>(new LegacyPatchEvent(id, changes, httpContext))).ToHttpResult(resultMapper))
        .Accepts<Delta<UpdateEvent>>("application/json", "application/*+json")
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .AddEndpointFilter<ConfigurationResponseEndpointFilter>()
        .WithTags("Event")
        .WithMetadata(
            new ObsoleteAttribute("Use PATCH /api/v2/events"),
            new EndpointDocumentation { RequestBodyRequired = true });

        // Heartbeat
        group.MapGet("events/session/heartbeat", async (HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? id = null, bool close = false)
            => (await mediator.InvokeAsync<Result>(new RecordEventHeartbeat(id, close, httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithSummary("Submit heartbeat")
        .WithMetadata(new EndpointDocumentation
        {
            ParameterDescriptions = new()
            {
                ["id"] = "The session id or user id.",
                ["close"] = "If true, the session will be closed.",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "No project id specified and no default project was found.",
                ["404"] = "No project was found.",
            }
        });

        // Submit via GET - v1 legacy
        endpoints.MapGet("api/v1/events/submit", async (HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result>(new SubmitEventByGet(null, 1, null, httpContext.Request.GetClientUserAgent(), httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .AddEndpointFilter<ConfigurationResponseEndpointFilter>()
        .WithTags("Event")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
        .WithMetadata(new ObsoleteAttribute("Use GET /api/v2/events/submit"))
        .WithMetadata(new EndpointDocumentation
        {
            AdditionalParameters = EventEndpointHelpers.SubmitGetAdditionalParameters,
            ResponseDescriptions = new()
            {
                ["400"] = "No project id specified and no default project was found.",
                ["404"] = "No project was found.",
                ["503"] = "The events could not be queued. Resend them after the Retry-After delay.",
            }
        });

        endpoints.MapGet("api/v1/events/submit/{type:minlength(1)}", async (string type, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result>(new SubmitEventByGet(null, 1, type, httpContext.Request.GetClientUserAgent(), httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .AddEndpointFilter<ConfigurationResponseEndpointFilter>()
        .WithTags("Event")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
        .WithMetadata(new ObsoleteAttribute("Use GET /api/v2/events/submit"))
        .WithMetadata(new EndpointDocumentation
        {
            AdditionalParameters = EventEndpointHelpers.SubmitGetAdditionalParameters,
            ResponseDescriptions = new()
            {
                ["400"] = "No project id specified and no default project was found.",
                ["404"] = "No project was found.",
                ["503"] = "The events could not be queued. Resend them after the Retry-After delay.",
            }
        });

        endpoints.MapGet("api/v1/projects/{projectId:objectid}/events/submit", async (string projectId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result>(new SubmitEventByGet(projectId, 1, null, httpContext.Request.GetClientUserAgent(), httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .AddEndpointFilter<ConfigurationResponseEndpointFilter>()
        .WithTags("Event")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
        .WithMetadata(new ObsoleteAttribute("Use GET /api/v2/events/submit"))
        .WithMetadata(new EndpointDocumentation
        {
            AdditionalParameters = EventEndpointHelpers.SubmitGetAdditionalParameters,
            ResponseDescriptions = new()
            {
                ["400"] = "No project id specified and no default project was found.",
                ["404"] = "No project was found.",
                ["503"] = "The events could not be queued. Resend them after the Retry-After delay.",
            }
        });

        endpoints.MapGet("api/v1/projects/{projectId:objectid}/events/submit/{type:minlength(1)}", async (string projectId, string type, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result>(new SubmitEventByGet(projectId, 1, type, httpContext.Request.GetClientUserAgent(), httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .AddEndpointFilter<ConfigurationResponseEndpointFilter>()
        .WithTags("Event")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
        .WithMetadata(new ObsoleteAttribute("Use GET /api/v2/events/submit"))
        .WithMetadata(new EndpointDocumentation
        {
            AdditionalParameters = EventEndpointHelpers.SubmitGetAdditionalParameters,
            ResponseDescriptions = new()
            {
                ["400"] = "No project id specified and no default project was found.",
                ["404"] = "No project was found.",
                ["503"] = "The events could not be queued. Resend them after the Retry-After delay.",
            }
        });

        // Submit via GET - v2
        group.MapGet("events/submit", async (HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? type = null)
            => (await mediator.InvokeAsync<Result>(new SubmitEventByGet(null, 2, type, httpContext.Request.GetClientUserAgent(), httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .AddEndpointFilter<ConfigurationResponseEndpointFilter>()
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
        .WithSummary("Submit event by GET")
        .WithDescription("""
            You can submit an event using an HTTP GET and query string parameters. Any unknown query string parameters will be added to the extended data of the event.

            Feature usage named build with a duration of 10:
            ```/events/submit?access_token=YOUR_API_KEY&type=usage&source=build&value=10```

            Log with message, geo and extended data
            ```/events/submit?access_token=YOUR_API_KEY&type=log&message=Hello World&source=server01&geo=32.85,-96.9613&randomproperty=true```
            """)
        .WithMetadata(new EndpointDocumentation
        {
            AdditionalParameters = EventEndpointHelpers.SubmitGetAdditionalParameters,
            ParameterDescriptions = new()
            {
                ["type"] = "The event type (ie. error, log message, feature usage).",
                ["source"] = "The event source (ie. machine name, log name, feature name).",
                ["message"] = "The event message.",
                ["reference"] = "An optional identifier to be used for referencing this event instance at a later time.",
                ["date"] = "The date that the event occurred on.",
                ["count"] = "The number of duplicated events.",
                ["value"] = "The value of the event if any.",
                ["geo"] = "The geo coordinates where the event happened.",
                ["tags"] = "A list of tags used to categorize this event (comma separated).",
                ["identity"] = "The user's identity that the event happened to.",
                ["identity.name"] = "The user's friendly name that the event happened to.",
                ["userAgent"] = "The user agent that submitted the event.",
                ["parameters"] = "Query string parameters that control what properties are set on the event",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "No project id specified and no default project was found.",
                ["404"] = "No project was found.",
                ["503"] = "The events could not be queued. Resend them after the Retry-After delay.",
            }
        });

        group.MapGet("events/submit/{type:minlength(1)}", async (string type, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result>(new SubmitEventByGet(null, 2, type, httpContext.Request.GetClientUserAgent(), httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .AddEndpointFilter<ConfigurationResponseEndpointFilter>()
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
        .WithSummary("Submit event type by GET")
        .WithDescription("""
            You can submit an event using an HTTP GET and query string parameters.

            Feature usage event named build with a value of 10:
            ```/events/submit/usage?access_token=YOUR_API_KEY&source=build&value=10```

            Log event with message, geo and extended data
            ```/events/submit/log?access_token=YOUR_API_KEY&message=Hello World&source=server01&geo=32.85,-96.9613&randomproperty=true```
            """)
        .WithMetadata(new EndpointDocumentation
        {
            AdditionalParameters = EventEndpointHelpers.SubmitGetAdditionalParameters,
            ParameterDescriptions = new()
            {
                ["type"] = "The event type (ie. error, log message, feature usage).",
                ["source"] = "The event source (ie. machine name, log name, feature name).",
                ["message"] = "The event message.",
                ["reference"] = "An optional identifier to be used for referencing this event instance at a later time.",
                ["date"] = "The date that the event occurred on.",
                ["count"] = "The number of duplicated events.",
                ["value"] = "The value of the event if any.",
                ["geo"] = "The geo coordinates where the event happened.",
                ["tags"] = "A list of tags used to categorize this event (comma separated).",
                ["identity"] = "The user's identity that the event happened to.",
                ["identity.name"] = "The user's friendly name that the event happened to.",
                ["userAgent"] = "The user agent that submitted the event.",
                ["parameters"] = "Query string parameters that control what properties are set on the event",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "No project id specified and no default project was found.",
                ["404"] = "No project was found.",
                ["503"] = "The events could not be queued. Resend them after the Retry-After delay.",
            }
        });

        group.MapGet("projects/{projectId:objectid}/events/submit", async (string projectId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper, string? type = null)
            => (await mediator.InvokeAsync<Result>(new SubmitEventByGet(projectId, 2, type, httpContext.Request.GetClientUserAgent(), httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .AddEndpointFilter<ConfigurationResponseEndpointFilter>()
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
        .WithSummary("Submit event type by GET for a specific project")
        .WithDescription("You can submit an event using an HTTP GET and query string parameters.\n\nFeature usage named build with a duration of 10:\n```/projects/{projectId}/events/submit?access_token=YOUR_API_KEY&type=usage&source=build&value=10```\n\nLog with message, geo and extended data\n```/projects/{projectId}/events/submit?access_token=YOUR_API_KEY&type=log&message=Hello World&source=server01&geo=32.85,-96.9613&randomproperty=true```")
        .WithMetadata(new EndpointDocumentation
        {
            AdditionalParameters = EventEndpointHelpers.SubmitGetAdditionalParameters,
            ParameterDescriptions = new()
            {
                ["projectId"] = "The identifier of the project.",
                ["source"] = "The event source (ie. machine name, log name, feature name).",
                ["message"] = "The event message.",
                ["reference"] = "An optional identifier to be used for referencing this event instance at a later time.",
                ["date"] = "The date that the event occurred on.",
                ["count"] = "The number of duplicated events.",
                ["value"] = "The value of the event if any.",
                ["geo"] = "The geo coordinates where the event happened.",
                ["tags"] = "A list of tags used to categorize this event (comma separated).",
                ["identity"] = "The user's identity that the event happened to.",
                ["identity.name"] = "The user's friendly name that the event happened to.",
                ["userAgent"] = "The user agent that submitted the event.",
                ["parameters"] = "Query String parameters that control what properties are set on the event",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "No project id specified and no default project was found.",
                ["404"] = "No project was found.",
                ["503"] = "The events could not be queued. Resend them after the Retry-After delay.",
            }
        });

        group.MapGet("projects/{projectId:objectid}/events/submit/{type:minlength(1)}", async (string projectId, string type, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result>(new SubmitEventByGet(projectId, 2, type, httpContext.Request.GetClientUserAgent(), httpContext))).ToHttpResult(resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .AddEndpointFilter<ConfigurationResponseEndpointFilter>()
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
        .WithSummary("Submit event type by GET for a specific project")
        .WithDescription("You can submit an event using an HTTP GET and query string parameters.\n\nFeature usage named build with a duration of 10:\n```/projects/{projectId}/events/submit?access_token=YOUR_API_KEY&type=usage&source=build&value=10```\n\nLog with message, geo and extended data\n```/projects/{projectId}/events/submit?access_token=YOUR_API_KEY&type=log&message=Hello World&source=server01&geo=32.85,-96.9613&randomproperty=true```")
        .WithMetadata(new EndpointDocumentation
        {
            AdditionalParameters = EventEndpointHelpers.SubmitGetAdditionalParameters,
            ParameterDescriptions = new()
            {
                ["projectId"] = "The identifier of the project.",
                ["type"] = "The event type (ie. error, log message, feature usage).",
                ["source"] = "The event source (ie. machine name, log name, feature name).",
                ["message"] = "The event message.",
                ["reference"] = "An optional identifier to be used for referencing this event instance at a later time.",
                ["date"] = "The date that the event occurred on.",
                ["count"] = "The number of duplicated events.",
                ["value"] = "The value of the event if any.",
                ["geo"] = "The geo coordinates where the event happened.",
                ["tags"] = "A list of tags used to categorize this event (comma separated).",
                ["identity"] = "The user's identity that the event happened to.",
                ["identity.name"] = "The user's friendly name that the event happened to.",
                ["userAgent"] = "The user agent that submitted the event.",
                ["parameters"] = "Query String parameters that control what properties are set on the event",
            },
            ResponseDescriptions = new()
            {
                ["400"] = "No project id specified and no default project was found.",
                ["404"] = "No project was found.",
                ["503"] = "The events could not be queued. Resend them after the Retry-After delay.",
            }
        });

        // Submit via POST - v1 legacy
        endpoints.MapPost("api/v1/error", async (HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => await SubmitEventByPostAsync(null, 1, httpContext, mediator, resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .AddEndpointFilter<ConfigurationResponseEndpointFilter>()
        .WithTags("Event")
        .Produces(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status202Accepted)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
        .WithMetadata(new ObsoleteAttribute("Use POST /api/v2/events"))
        .WithMetadata(new RequestBodyContentAttribute("application/json", "text/plain"))
        .WithMetadata(new EndpointDocumentation
        {
            AdditionalParameters = EventEndpointHelpers.PostUserAgentParameter,
            ResponseDescriptions = new()
            {
                ["202"] = "Accepted",
                ["400"] = "No project id specified and no default project was found.",
                ["404"] = "No project was found.",
                ["415"] = "The content type or content encoding is not supported.",
                ["503"] = "The events could not be queued. Resend them after the Retry-After delay.",
            }
        });

        endpoints.MapPost("api/v1/events", async (HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => await SubmitEventByPostAsync(null, 1, httpContext, mediator, resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .AddEndpointFilter<ConfigurationResponseEndpointFilter>()
        .WithTags("Event")
        .Produces(StatusCodes.Status202Accepted)
        .Produces(StatusCodes.Status413RequestEntityTooLarge)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
        .WithMetadata(new ObsoleteAttribute("Use POST /api/v2/events"))
        .WithMetadata(new RequestBodyContentAttribute("application/json", "text/plain"))
        .WithMetadata(new EndpointDocumentation
        {
            AdditionalParameters = EventEndpointHelpers.PostUserAgentParameter,
            ResponseDescriptions = new()
            {
                ["202"] = "Accepted",
                ["400"] = "No project id specified and no default project was found.",
                ["404"] = "No project was found.",
                ["415"] = "The content type or content encoding is not supported.",
                ["503"] = "The events could not be queued. Resend them after the Retry-After delay.",
            }
        });

        endpoints.MapPost("api/v1/projects/{projectId:objectid}/events", async (string projectId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => await SubmitEventByPostAsync(projectId, 1, httpContext, mediator, resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .AddEndpointFilter<ConfigurationResponseEndpointFilter>()
        .WithTags("Event")
        .Produces(StatusCodes.Status202Accepted)
        .Produces(StatusCodes.Status413RequestEntityTooLarge)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
        .WithMetadata(new ObsoleteAttribute("Use POST /api/v2/events"))
        .WithMetadata(new RequestBodyContentAttribute("application/json", "text/plain"))
        .WithMetadata(new EndpointDocumentation
        {
            AdditionalParameters = EventEndpointHelpers.PostUserAgentParameter,
            ResponseDescriptions = new()
            {
                ["202"] = "Accepted",
                ["400"] = "No project id specified and no default project was found.",
                ["404"] = "No project was found.",
                ["415"] = "The content type or content encoding is not supported.",
                ["503"] = "The events could not be queued. Resend them after the Retry-After delay.",
            }
        });

        // Submit via POST - v2
        group.MapPost("events", async (HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => await SubmitEventByPostAsync(null, 2, httpContext, mediator, resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .AddEndpointFilter<ConfigurationResponseEndpointFilter>()
        .Produces(StatusCodes.Status202Accepted)
        .Produces(StatusCodes.Status413RequestEntityTooLarge)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
        .WithSummary("Submit event by POST")
        .WithDescription("""
            You can create an event by posting any uncompressed or compressed (gzip or deflate) string or json object. If we know how to handle it we will create a new event. If none of the JSON properties match the event object then we will create a new event and place your JSON object into the events data collection.

            You can also post a multi-line string. We automatically split strings by the \n character and create a new log event for every line.

            Simple event:
            ```{ "message": "Exceptionless is amazing!" }```

            Simple log event with user identity:
            ```{ "type": "log", "message": "Exceptionless is amazing!", "date":"2030-01-01T12:00:00.0000000-05:00", "@user":{ "identity":"123456789", "name": "Test User" } }```

            Multiple events from string content:
            ```Exceptionless is amazing!
            Exceptionless is really amazing!```

            Simple error:
            ```{ "type": "error", "date":"2030-01-01T12:00:00.0000000-05:00", "@simple_error": { "message": "Simple Exception", "type": "System.Exception", "stack_trace": "   at Client.Tests.ExceptionlessClientTests.CanSubmitSimpleException() in ExceptionlessClientTests.cs:line 77" } }```
            """)
        .WithMetadata(new RequestBodyContentAttribute("application/json", "text/plain"))
        .WithMetadata(new EndpointDocumentation
        {
            AdditionalParameters = EventEndpointHelpers.PostUserAgentParameter,
            ParameterDescriptions = new()
            {
                ["userAgent"] = "The user agent that submitted the event.",
            },
            ResponseDescriptions = new()
            {
                ["202"] = "Accepted",
                ["400"] = "No project id specified and no default project was found.",
                ["404"] = "No project was found.",
                ["415"] = "The content type or content encoding is not supported.",
                ["503"] = "The events could not be queued. Resend them after the Retry-After delay.",
            }
        });

        group.MapPost("projects/{projectId:objectid}/events", async (string projectId, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => await SubmitEventByPostAsync(projectId, 2, httpContext, mediator, resultMapper))
        .RequireAuthorization(AuthorizationRoles.ClientPolicy)
        .AddEndpointFilter<ConfigurationResponseEndpointFilter>()
        .Produces(StatusCodes.Status202Accepted)
        .Produces(StatusCodes.Status413RequestEntityTooLarge)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
        .WithSummary("Submit event by POST for a specific project")
        .WithDescription("""
            You can create an event by posting any uncompressed or compressed (gzip or deflate) string or json object. If we know how to handle it we will create a new event. If none of the JSON properties match the event object then we will create a new event and place your JSON object into the events data collection.

            You can also post a multi-line string. We automatically split strings by the \n character and create a new log event for every line.

            Simple event:
            ```{ "message": "Exceptionless is amazing!" }```

            Simple log event with user identity:
            ```{ "type": "log", "message": "Exceptionless is amazing!", "date":"2030-01-01T12:00:00.0000000-05:00", "@user":{ "identity":"123456789", "name": "Test User" } }```

            Multiple events from string content:
            ```Exceptionless is amazing!
            Exceptionless is really amazing!```

            Simple error:
            ```{ "type": "error", "date":"2030-01-01T12:00:00.0000000-05:00", "@simple_error": { "message": "Simple Exception", "type": "System.Exception", "stack_trace": "   at Client.Tests.ExceptionlessClientTests.CanSubmitSimpleException() in ExceptionlessClientTests.cs:line 77" } }```
            """)
        .WithMetadata(new RequestBodyContentAttribute("application/json", "text/plain"))
        .WithMetadata(new EndpointDocumentation
        {
            AdditionalParameters = EventEndpointHelpers.PostUserAgentParameter,
            ParameterDescriptions = new()
            {
                ["projectId"] = "The identifier of the project.",
                ["userAgent"] = "The user agent that submitted the event.",
            },
            ResponseDescriptions = new()
            {
                ["202"] = "Accepted",
                ["400"] = "No project id specified and no default project was found.",
                ["404"] = "No project was found.",
                ["415"] = "The content type or content encoding is not supported.",
                ["503"] = "The events could not be queued. Resend them after the Retry-After delay.",
            }
        });

        // Delete
        group.MapDelete("events/{ids:objectids}", async (string ids, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
            => (await mediator.InvokeAsync<Result<WorkInProgressResult>>(new DeleteEvents(ids, httpContext))).ToHttpResult(resultMapper))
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
                ["ids"] = "A comma-delimited list of event identifiers.",
            },
            ResponseDescriptions = new()
            {
                ["202"] = "Accepted",
                ["400"] = "One or more validation errors occurred.",
                ["404"] = "One or more event occurrences were not found.",
                ["500"] = "An error occurred while deleting one or more event occurrences.",
            }
        });

        return endpoints;
    }

    private static async Task<HttpIResult> SubmitEventByPostAsync(string? projectId, int apiVersion, HttpContext httpContext, IMediator mediator, IMediatorResultMapper<HttpIResult> resultMapper)
    {
        var contentTypeResult = ApiValidation.ValidateContentType(httpContext.Request, "application/json", "text/plain");
        if (contentTypeResult is not null)
            return contentTypeResult;

        if (httpContext.Request.ContentLength is <= 0)
            return Microsoft.AspNetCore.Http.Results.StatusCode(StatusCodes.Status202Accepted);

        var contentEncodingResult = ApiValidation.ValidateContentEncoding(httpContext.Request);
        if (contentEncodingResult is not null)
            return contentEncodingResult;

        return (await mediator.InvokeAsync<Result>(new SubmitEventByPost(projectId, apiVersion, httpContext.Request.GetClientUserAgent(), httpContext))).ToHttpResult(resultMapper);
    }
}

internal static class EventEndpointHelpers
{
    /// <summary>
    /// Additional parameters for all event submit GET endpoints.
    /// These are read from HttpContext/query string rather than method parameters.
    /// </summary>
    public static readonly List<AdditionalParameterDefinition> SubmitGetAdditionalParameters =
    [
        new("environment", "query", Description: "The deployment environment (for example, production or staging). Names are identifiers of 1 to 64 letters, digits, periods, underscores, or hyphens that start with a letter or digit; casing is preserved and missing or invalid names remain unspecified."),
        new("source", "query", Description: "The event source (ie. machine name, log name, feature name)."),
        new("message", "query", Description: "The event message."),
        new("reference", "query", Description: "An optional identifier to be used for referencing this event instance at a later time."),
        new("date", "query", Description: "The date that the event occurred on."),
        new("count", "query", Description: "The number of duplicated events.", Type: "integer", Format: "int32"),
        new("value", "query", Description: "The value of the event if any.", Type: "number", Format: "double"),
        new("geo", "query", Description: "The geo coordinates where the event happened."),
        new("tags", "query", Description: "A list of tags used to categorize this event (comma separated)."),
        new("identity", "query", Description: "The user's identity that the event happened to."),
        new("identity.name", "query", Description: "The user's friendly name that the event happened to."),
        new("userAgent", "header", Description: "The user agent that submitted the event."),
        new("parameters", "query", Description: "Query string parameters that control what properties are set on the event", Type: "array"),
    ];

    /// <summary>
    /// Additional parameters for POST event endpoints (just userAgent header).
    /// </summary>
    public static readonly List<AdditionalParameterDefinition> PostUserAgentParameter =
    [
        new("userAgent", "header", Description: "The user agent that submitted the event."),
    ];
}
