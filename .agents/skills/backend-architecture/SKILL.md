---
name: backend-architecture
description: Apply Exceptionless backend boundaries when changing API endpoints, mediator handlers, services, or jobs.
---

# Backend Architecture

## Current boundaries

- `src/Exceptionless.Web/Api/Endpoints/`: Minimal API route registration, binding, authorization, and response metadata.
- `Api/Messages/` and `Api/Handlers/`: mediator requests and their application behavior. Follow the corresponding endpoint family.
- `Api/Filters/`, `Api/Infrastructure/`, and `Api/Results/`: shared validation, request helpers, and HTTP result mapping.
- `Exceptionless.Core`: domain models, services, repositories, billing, and serialization.
- `Exceptionless.Insulation`: provider implementations for storage, caching, mail, and other infrastructure.
- `Exceptionless.Job`: background processing.

For an endpoint example, read `src/Exceptionless.Web/Api/Endpoints/OrganizationEndpoints.cs` together with its messages and handler. Endpoint groups use `AuthorizationRoles` policies and `AutoValidationEndpointFilter`; mediator results map through `ToHttpResult` and the configured result mapper. Preserve the endpoint's response and authorization contract rather than recreating it from a generic example.

## Repository conventions

Keep domain behavior in Core: Web and Job consume Core, while Insulation supplies infrastructure implementations. Do not move HTTP concerns into domain services.

- Inject `AppOptions` directly. Non-secret settings use `appsettings.yml`; environment overrides use the `EX_` prefix.
- Use Foundatio abstractions for cache, queue, message bus, file storage, distributed locks, and resilience. Use [foundatio-repositories](../foundatio-repositories/SKILL.md) for Elasticsearch operations.
- Queue entries complete after durable processing succeeds. Distinguish retryable failures from invalid input.
- Propagate cancellation where supported. Use structured logging and `ExceptionlessState` scopes for organization/project context.
- Real-time messages go through `MessageBusBroker`, which sends the same JSON to `SseConnectionManager` streams and `WebSocketConnectionManager` sockets, backed by the message bus.
- Follow root guidance for OpenAPI snapshots and compatibility. See [serialization architecture](../../../docs/serialization-architecture.md) when changing JSON behavior.

## Event pipeline

- Jobs run the pipeline and read the results from each `EventContext`. Do not inject a plugin into a job or an action. Add a step to `IEventProcessorPlugin` and call it through `EventPluginManager`.
- Pass every context of the batch to the plugins. Each plugin decides which ones it handles.
- `IsSaved` and `HasError` are independent. When a step after the save fails, set the error, log a warning with the event ID, and do not retry the event, because a retry saves it twice.
- Do not restore a value on the event after a failure. Keep what a later step needs on the context.
- Validate a value from a client before you use it in a cache key. Skip the cache when the value is invalid.

## Implementation details

- Prefer `is` and `is not` for constant and null patterns. Compare string values with `String.Equals` and an explicit `StringComparison`. Use `Exceptionless.DateTimeExtensions` for date ordering, preserving inclusive boundaries.
- Prefer constructor injection and readonly dependency fields. When explicitly resolving a service, assign it to a named variable before accessing a member or passing it as an argument; never chain a service lookup and invocation. Follow `.editorconfig`, use the `Async` suffix for asynchronous methods, and avoid adding regions.
- Use `ICacheClient`, `IQueue<T>`, `IMessageBus`, `IFileStorage`, `ILockProvider`, and `IResiliencePolicyProvider` rather than creating provider-specific parallel abstractions.
- Follow the cache key rule in the root `AGENTS.md`. A repository's `Cache` already adds the entity name, so `Project:{id}:{kind}` in `StackRepository` is stored as `Stack:Project:{id}:{kind}`. Do not rename an existing key only to match the rule: during a deploy, old and new processes would use different entries, which matters for counters, throttles, and claims.
- Do not add code only to handle what an older version left in a short-lived cache entry. The entry expires on its own.
- Start independent I/O as early as possible and finish with one `Task.WhenAll`. Work that only builds the next request can run while the first one is in flight.
- Validate arguments first with `ArgumentException.ThrowIf...` helpers, followed by a blank line. Do not `throw` inside a ternary (`a ? b : throw ...`); use an `if` with the `throw` on its own line. `?? throw` and a `throw` in a switch expression are fine.
- Pass the domain object a method needs, such as the `Project`, instead of a wider object like a queue entry. Do not expose types of a third-party SDK from our interfaces; return a small record of our own.
- Return `ReadOnlyDictionary<TKey, TValue>.Empty` or `[]` for an empty result instead of a new collection.
- Queue consumers commonly derive from `QueueJobBase<T>`; scheduled jobs use bases such as `JobWithLockBase` and `[Job]` scheduling attributes. Preserve lock, completion, abandonment, and cancellation behavior when modifying a job. Invalid input should not enter an endless retry cycle.
- Use DataAnnotations and the existing MiniValidation integration for model validation. Preserve endpoint binding/validation errors and mediator-to-HTTP result mapping; inspect `Api/Filters/AutoValidationEndpointFilter.cs`, `Api/Results/ApiResultMapper.cs`, and the endpoint's tests for the expected status and ProblemDetails shape.
- Use structured message templates, not interpolated log messages, and `ExceptionlessState` for shared context. Never log passwords, API keys, full tokens, or sensitive payloads; prefer necessary identifiers and safe summaries.
