using System.Net.Http.Headers;
using System.Net;
using Exceptionless.Core.Authorization;
using Exceptionless.Core.Services;
using Exceptionless.Web.Api.Messages;
using Exceptionless.Web.Models.OAuth;
using Foundatio.Mediator;
using HttpIResult = Microsoft.AspNetCore.Http.IResult;
using Microsoft.AspNetCore.Mvc;

namespace Exceptionless.Web.Api.Endpoints;

public static class OAuthEndpoints
{
    public static IEndpointRouteBuilder MapOAuthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(".well-known/oauth-authorization-server", async (IMediator mediator)
            => await mediator.InvokeAsync<HttpIResult>(new GetAuthorizationServerMetadata()))
            .AllowAnonymous()
            .WithTags("OAuth")
            .WithDescription("OAuth issuer and endpoint URLs use the configured public ApiUrl origin, falling back to BaseURL when ApiUrl is unset.")
            .Produces<OAuthAuthorizationServerMetadata>();

        endpoints.MapGet(".well-known/oauth-protected-resource/mcp", async (IMediator mediator)
            => await mediator.InvokeAsync<HttpIResult>(new GetMcpProtectedResourceMetadata()))
            .AllowAnonymous()
            .WithTags("OAuth")
            .WithDescription("MCP resource and authorization server URLs use the configured public ApiUrl origin, falling back to BaseURL when ApiUrl is unset.")
            .Produces<OAuthProtectedResourceMetadata>();

        endpoints.MapGet(".well-known/oauth-protected-resource/api/v2", async (IMediator mediator)
            => await mediator.InvokeAsync<HttpIResult>(new GetRestApiProtectedResourceMetadata()))
            .AllowAnonymous()
            .WithTags("OAuth")
            .WithDescription("REST API resource and authorization server URLs use the configured public ApiUrl origin, falling back to BaseURL when ApiUrl is unset.")
            .Produces<OAuthProtectedResourceMetadata>();

        var group = endpoints.MapGroup("api/v2/oauth")
            .WithTags("OAuth");

        group.MapGet("authorize", async (
            IMediator mediator,
            [FromQuery(Name = "client_id")] string? clientId = null,
            [FromQuery(Name = "response_type")] string? responseType = null,
            [FromQuery(Name = "redirect_uri")] string? redirectUri = null,
            [FromQuery] string? scope = null,
            [FromQuery] string? state = null,
            [FromQuery(Name = "code_challenge")] string? codeChallenge = null,
            [FromQuery(Name = "code_challenge_method")] string? codeChallengeMethod = null,
            [FromQuery] string? resource = null)
                => await mediator.InvokeAsync<HttpIResult>(new RedirectToAuthorizeBridge()))
            .AllowAnonymous()
            .WithDescription("Redirects to /oauth/authorize on the configured application BaseURL, preserving the authorization request query string.")
            .Produces(StatusCodes.Status302Found);

        group.MapPost("authorize", async (IMediator mediator, [FromBody] OAuthAuthorizeForm form)
            => await mediator.InvokeAsync<HttpIResult>(new CompleteOAuthAuthorization(form)))
            .RequireAuthorization(AuthorizationRoles.UserPolicy)
            .Accepts<OAuthAuthorizeForm>("application/json", "application/*+json", "application/octet-stream", "text/json", "text/plain")
            .Produces<OAuthAuthorizeResponse>()
            .Produces<OAuthErrorResponse>(StatusCodes.Status400BadRequest);

        group.MapPost("authorize/consent", async (IMediator mediator, [FromBody] OAuthAuthorizeForm form)
            => await mediator.InvokeAsync<HttpIResult>(new GetOAuthAuthorizeConsent(form)))
            .RequireAuthorization(AuthorizationRoles.UserPolicy)
            .Accepts<OAuthAuthorizeForm>("application/json", "application/*+json", "application/octet-stream", "text/json", "text/plain")
            .Produces<OAuthAuthorizeConsentResponse>()
            .Produces<OAuthErrorResponse>(StatusCodes.Status400BadRequest);

        group.MapPost("register", async (IMediator mediator, [FromBody] OAuthClientRegistrationRequest request)
            => await mediator.InvokeAsync<HttpIResult>(new RegisterOAuthClient(request)))
            .AllowAnonymous()
            .Accepts<OAuthClientRegistrationRequest>("application/json", "application/*+json", "application/octet-stream", "text/json", "text/plain")
            .Produces<OAuthClientRegistrationResponse>(StatusCodes.Status201Created)
            .Produces<OAuthErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<OAuthErrorResponse>(StatusCodes.Status429TooManyRequests);

        group.MapPost("token", IssueTokenAsync)
            .AllowAnonymous()
            .Accepts<OAuthTokenForm>("application/x-www-form-urlencoded")
            .Produces<OAuthTokenResponse>()
            .Produces<OAuthErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<OAuthErrorResponse>(StatusCodes.Status401Unauthorized)
            .DisableAntiforgery();

        group.MapPost("revoke", RevokeTokenAsync)
            .AllowAnonymous()
            .Accepts<OAuthRevokeForm>("application/x-www-form-urlencoded")
            .Produces(StatusCodes.Status200OK)
            .DisableAntiforgery();

        return endpoints;
    }

    private static async Task<HttpIResult> IssueTokenAsync(IMediator mediator, HttpRequest request, CancellationToken cancellationToken)
    {
        var form = await request.ReadFormAsync(cancellationToken);
        bool basicAuthentication = AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var authorization)
            && String.Equals(authorization.Scheme, nameof(AuthenticationSchemes.Basic), StringComparison.OrdinalIgnoreCase);
        if (basicAuthentication || GetFormValue(form, "client_secret") is not null
            || GetFormValue(form, "client_assertion") is not null || GetFormValue(form, "client_assertion_type") is not null)
        {
            if (basicAuthentication)
                request.HttpContext.Response.Headers.WWWAuthenticate = $"{nameof(AuthenticationSchemes.Basic)} realm=\"OAuth\"";

            return TypedResults.Json(new OAuthErrorResponse
            {
                Error = "invalid_client",
                ErrorDescription = "This token endpoint supports only public clients using token_endpoint_auth_method 'none'."
            }, statusCode: basicAuthentication ? StatusCodes.Status401Unauthorized : StatusCodes.Status400BadRequest);
        }

        var tokenForm = new OAuthTokenForm
        {
            GrantType = GetFormValue(form, "grant_type") ?? String.Empty,
            Code = GetFormValue(form, "code"),
            RedirectUri = GetFormValue(form, "redirect_uri"),
            ClientId = GetFormValue(form, "client_id"),
            CodeVerifier = GetFormValue(form, "code_verifier"),
            RefreshToken = GetFormValue(form, "refresh_token"),
            Resource = GetFormValue(form, "resource")
        };

        return await mediator.InvokeAsync<HttpIResult>(new IssueOAuthToken(tokenForm));
    }

    private static async Task<HttpIResult> RevokeTokenAsync(IMediator mediator, HttpRequest request, CancellationToken cancellationToken)
    {
        var form = await request.ReadFormAsync(cancellationToken);
        var revokeForm = new OAuthRevokeForm
        {
            Token = GetFormValue(form, "token"),
            ClientId = GetFormValue(form, "client_id")
        };

        return await mediator.InvokeAsync<HttpIResult>(new RevokeOAuthToken(revokeForm));
    }

    private static string? GetFormValue(IFormCollection form, string key)
    {
        string? value = form[key].FirstOrDefault();
        return String.IsNullOrWhiteSpace(value) ? null : value;
    }
}
