using Exceptionless.Core.Extensions;
using Exceptionless.Core.Repositories;
using Exceptionless.Web.Hubs;
using Exceptionless.Web.Utility.OpenApi;
using Microsoft.AspNetCore.Authentication;
using HttpResults = Microsoft.AspNetCore.Http.Results;

namespace Exceptionless.Web.Api.Endpoints;

public static class PushEndpoints
{
    public static IEndpointRouteBuilder MapPushEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("api/v2/push", StreamMessagesAsync)
            .Produces<string>(StatusCodes.Status200OK, "text/event-stream")
            .Produces(StatusCodes.Status401Unauthorized)
            .WithTags("Push")
            .WithSummary("Stream real-time messages")
            .WithDescription("""
                Streams changes to the current user's organizations as server-sent events. The data of each event is a JSON object
                with a `type` and a `message`; ignore events without a type, which keep the connection open. Messages sent while a
                client is disconnected are not replayed, so refetch current state after reconnecting.
                """)
            .WithMetadata(new EndpointDocumentation
            {
                ResponseDescriptions = new()
                {
                    ["401"] = "A signed-in user is required.",
                }
            });

        return endpoints;
    }

    // The user is checked here because an authorization policy would also reject WebSocket handshakes on this route with a
    // 401. WebSocket clients rely on the handshake succeeding and then closing with code 4401.
    private static async Task<IResult> StreamMessagesAsync(HttpContext context, SseConnectionManager connectionManager, ITokenRepository tokenRepository, IUserRepository userRepository, IHostApplicationLifetime lifetime)
    {
        if (context.User.GetUserId() is not { } userId)
            return HttpResults.Unauthorized();

        var expiresUtc = context.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult?.Properties?.ExpiresUtc ?? DateTimeOffset.MaxValue;

        string[] organizationIds = context.User.GetOrganizationIds();
        string? tokenId = context.User.GetLoggedInUsersTokenId();

        // Proxies such as nginx buffer responses by default.
        context.Response.Headers["X-Accel-Buffering"] = "no";

        try
        {
            var messages = connectionManager.StreamAsync(userId, organizationIds, expiresUtc, IsAccessCurrentAsync, context.Abort, lifetime.ApplicationStopping);
            await HttpResults.ServerSentEvents(messages).ExecuteAsync(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The client disconnected during a write.
        }

        return HttpResults.Empty;

        // Reads without the cache, because another server may have made the change.
        async Task<bool> IsAccessCurrentAsync()
        {
            var user = await userRepository.GetByIdAsync(userId);
            if (user is null || !user.OrganizationIds.ToHashSet(StringComparer.Ordinal).SetEquals(organizationIds))
                return false;

            // Basic authentication with a password has no token.
            if (String.IsNullOrEmpty(tokenId))
                return true;

            var token = await tokenRepository.GetByIdAsync(tokenId);
            return token is { IsDisabled: false, IsSuspended: false } && user.HasValidAuthenticationVersion(token.AuthenticationVersion);
        }
    }
}
