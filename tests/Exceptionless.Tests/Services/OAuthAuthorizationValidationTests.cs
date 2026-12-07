using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Exceptionless.Core.Authorization;
using Exceptionless.Core.Configuration;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Foundatio.Caching;
using Xunit;

namespace Exceptionless.Tests.Services;

public sealed class OAuthAuthorizationValidationTests
{
    private const string Resource = "http://localhost/mcp";
    private const string RedirectUri = "http://localhost/callback";
    private const string FourReadScopes = "mcp:read projects:read stacks:read events:read";
    private const string AllScopes = "mcp:read projects:read stacks:read stacks:write events:read offline_access";

    [Fact]
    public void GetActiveOAuthOrganizationIds_RemovedMembership_ReturnsNoOrganizations()
    {
        // Arrange
        var user = new User { OrganizationIds = new HashSet<string>(["organization-1"]) };
        var token = new OAuthToken { OrganizationIds = ["organization-1"] };
        user.OrganizationIds.Clear();

        // Act
        var organizationIds = user.GetActiveOAuthOrganizationIds(token);

        // Assert
        Assert.Empty(organizationIds);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ToIdentity_OAuthGrant_DoesNotInheritGlobalRoleOrForeignOrganization(bool globalAdministrator, bool writeScope)
    {
        // Arrange
        var user = new User
        {
            Id = "user-1",
            EmailAddress = "member@example.test",
            Roles = new HashSet<string>(globalAdministrator ? [AuthorizationRoles.User, AuthorizationRoles.GlobalAdmin] : [AuthorizationRoles.User]),
            OrganizationIds = new HashSet<string>(["organization-1"])
        };
        var token = new OAuthToken
        {
            Id = "token-1",
            ClientId = "client-1",
            Resource = Resource,
            Scopes = writeScope ? [AuthorizationRoles.McpRead, AuthorizationRoles.StacksWrite, AuthorizationRoles.OfflineAccess] : [AuthorizationRoles.McpRead],
            OrganizationIds = ["organization-1", "foreign-organization"]
        };

        // Act
        var identity = user.ToIdentity(token);

        // Assert
        Assert.DoesNotContain(identity.Claims, claim => claim.Type == ClaimTypes.Role && claim.Value == AuthorizationRoles.GlobalAdmin);
        Assert.Equal(writeScope, identity.HasClaim(ClaimTypes.Role, AuthorizationRoles.StacksWrite));
        Assert.Equal("organization-1", identity.FindFirst(IdentityUtils.OrganizationIdsClaim)?.Value);
    }

    [Theory]
    [InlineData(FourReadScopes, AllScopes, "stacks:write, offline_access")]
    [InlineData(AllScopes, AllScopes, null)]
    [InlineData(FourReadScopes, FourReadScopes, null)]
    [InlineData(FourReadScopes, "mcp:read", null)]
    public async Task ValidateAuthorizationRequestAsync_ClientScopeCombinations_EnforcesAllowedScopes(string? clientScopes, string requestScopes, string? deniedScopes)
    {
        // Arrange
        var (service, application) = CreateService(clientScopes);
        string[] originalScopes = application.Scopes.ToArray();

        // Act
        var result = await service.ValidateAuthorizationRequestAsync(CreateRequest(requestScopes), Resource, OAuthService.McpResource);

        // Assert
        Assert.Equal(deniedScopes is null, result.IsValid);
        Assert.Equal(originalScopes, application.Scopes);
        if (deniedScopes is not null)
        {
            Assert.Equal("invalid_scope", result.Error);
            Assert.Equal($"Scopes not allowed for this application: {deniedScopes}. Restart authorization with scopes allowed for this application.", result.ErrorDescription);
            Assert.Empty(result.Scopes);
        }
    }

    [Theory]
    [InlineData(FourReadScopes, AllScopes, FourReadScopes, null)]
    [InlineData(AllScopes, AllScopes, AllScopes, null)]
    [InlineData("projects:read", "mcp:read projects:read", null, "Scopes not allowed for this application: mcp:read.")]
    [InlineData("mcp:read", "projects:read offline_access", null, "One or more required resource scopes are missing.")]
    [InlineData(AllScopes, "mcp:read unknown", null, "One or more scopes are not allowed for this application.")]
    public async Task ValidateAuthorizationRequestAsync_NarrowToClientScopes_DropsOnlyOptionalSupportedScopes(string? clientScopes, string requestScopes, string? expectedScopes, string? expectedError)
    {
        // Arrange
        var (service, _) = CreateService(clientScopes);

        // Act
        var result = await service.ValidateAuthorizationRequestAsync(CreateRequest(requestScopes), Resource, OAuthService.McpResource, narrowToClientScopes: true);

        // Assert
        Assert.Equal(expectedScopes is not null, result.IsValid);
        if (expectedScopes is not null)
            Assert.Equal(expectedScopes.Split(' '), result.Scopes);
        else
            Assert.StartsWith(expectedError!, result.ErrorDescription);
    }

    [Theory]
    [InlineData("")]
    [InlineData("offline_access")]
    [InlineData("projects:read")]
    [InlineData("mcp:read <script>unknown</script>")]
    public async Task ValidateAuthorizationRequestAsync_InvalidScopes_DeniesWithoutReflectingUnknownScopes(string scopes)
    {
        // Arrange
        var (service, _) = CreateService(AllScopes);

        // Act
        var result = await service.ValidateAuthorizationRequestAsync(CreateRequest(scopes), Resource, OAuthService.McpResource);

        // Assert
        Assert.False(result.IsValid);
        Assert.Equal("invalid_scope", result.Error);
        Assert.DoesNotContain("<script>", result.ErrorDescription);
        Assert.Empty(result.Scopes);
    }

    [Theory]
    [InlineData("""{"token_endpoint_auth_method":"private_key_jwt","token_endpoint_auth_methods_supported":["none","private_key_jwt"]}""", true)]
    [InlineData("""{"token_endpoint_auth_methods_supported":["none"]}""", true)]
    [InlineData("""{"token_endpoint_auth_method":"none","token_endpoint_auth_methods_supported":["private_key_jwt"]}""", false)]
    [InlineData("""{"token_endpoint_auth_method":"none","token_endpoint_auth_methods_supported":[]}""", false)]
    [InlineData("""{"token_endpoint_auth_method":"private_key_jwt"}""", false)]
    [InlineData("""{"token_endpoint_auth_method":"none"}""", true)]
    [InlineData("{}", true)]
    public async Task ValidateAuthorizationRequestAsync_ClientMetadata_RequiresSupportedAuthenticationMethod(string authenticationMetadata, bool expectedValid)
    {
        // Arrange
        const string clientId = "https://oauth.example/auth-methods.json";
        var metadata = JsonSerializer.Deserialize<OAuthClientMetadataDocument>(authenticationMetadata)! with
        {
            ClientId = clientId,
            ClientName = "Example Metadata Client",
            RedirectUris = [RedirectUri]
        };

        var repository = DispatchProxy.Create<IOAuthApplicationRepository, ApplicationRepositoryProxy>();
        var applications = (ApplicationRepositoryProxy)(object)repository;
        var service = new OAuthService(new OAuthServerOptions(), new InMemoryCacheClient(), null!, repository, new StaticClientMetadataService(metadata), null!, null!, TimeProvider.System);
        var request = CreateRequest(FourReadScopes) with { ClientId = clientId };

        // Act
        var result = await service.ValidateAuthorizationRequestAsync(request, Resource, OAuthService.McpResource, narrowToClientScopes: true);

        // Assert
        Assert.Equal(expectedValid, result.IsValid);
        Assert.Equal(expectedValid ? null : "invalid_client", result.Error);
        Assert.Equal(expectedValid ? 1 : 0, applications.Added.Count);
    }

    [Theory]
    [InlineData("unknown", "invalid_client", "Unknown OAuth client.")]
    [InlineData("disabled", "invalid_client", "Unknown OAuth client.")]
    [InlineData("redirect", "invalid_request", "Invalid redirect_uri.")]
    [InlineData("pkce", "invalid_request", "PKCE S256 is required.")]
    [InlineData("resource", "invalid_target", "The requested resource is not supported.")]
    public async Task ValidateAuthorizationRequestAsync_InvalidSecurityParameters_DoesNotDiscloseClientScopeDetails(string scenario, string error, string description)
    {
        // Arrange
        var (service, application) = CreateService(FourReadScopes);
        application.IsDisabled = scenario == "disabled";
        var request = CreateRequest(AllScopes) with
        {
            ClientId = scenario == "unknown" ? "unknown" : application.ClientId,
            RedirectUri = scenario == "redirect" ? "https://attacker.example/callback" : RedirectUri,
            CodeChallenge = scenario == "pkce" ? "invalid" : new string('a', 43),
            Resource = scenario == "resource" ? "http://localhost/other" : Resource
        };

        // Act
        var result = await service.ValidateAuthorizationRequestAsync(request, Resource, OAuthService.McpResource);

        // Assert
        Assert.False(result.IsValid);
        Assert.Equal(error, result.Error);
        Assert.Equal(description, result.ErrorDescription);
        Assert.Empty(result.Scopes);
    }

    private static OAuthAuthorizeRequest CreateRequest(string scopes) => new()
    {
        ClientId = "test-client",
        ResponseType = "code",
        RedirectUri = RedirectUri,
        CodeChallenge = new string('a', 43),
        CodeChallengeMethod = OAuthService.CodeChallengeMethod,
        Resource = Resource,
        Scope = scopes
    };

    private static (OAuthService Service, OAuthApplication Application) CreateService(string? scopes)
    {
        var application = new OAuthApplication
        {
            ClientId = "test-client",
            Name = "Test Client",
            RedirectUris = [RedirectUri],
            Scopes = scopes?.Split(' ') ?? OAuthService.DefaultScopes.ToArray()
        };
        var repository = DispatchProxy.Create<IOAuthApplicationRepository, ApplicationRepositoryProxy>();
        ((ApplicationRepositoryProxy)(object)repository).Application = application;
        var service = new OAuthService(new OAuthServerOptions(), null!, null!, repository, null!, null!, null!, TimeProvider.System);
        return (service, application);
    }

    private sealed class StaticClientMetadataService(OAuthClientMetadataDocument metadata) : IOAuthClientMetadataService
    {
        public Task<OAuthClientMetadataDocument?> GetClientMetadataAsync(string clientId)
            => Task.FromResult<OAuthClientMetadataDocument?>(String.Equals(clientId, metadata.ClientId, StringComparison.Ordinal) ? metadata : null);
    }

    private class ApplicationRepositoryProxy : DispatchProxy
    {
        public OAuthApplication? Application { get; set; }
        public List<OAuthApplication> Added { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IOAuthApplicationRepository.GetByClientIdAsync))
                return Task.FromResult(Application is not null && args?[0] as string == Application.ClientId ? Application : null);

            if (targetMethod?.Name == nameof(IOAuthApplicationRepository.AddAsync) && args?[0] is OAuthApplication added)
            {
                Added.Add(added);
                return Task.FromResult(added);
            }

            throw new NotSupportedException($"Unexpected repository call: {targetMethod?.Name}");
        }
    }
}
