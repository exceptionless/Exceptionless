using System.Security.Claims;
using System.Text.Json;
using Exceptionless.Core;
using Exceptionless.Core.Authorization;
using Exceptionless.Core.Configuration;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Lock;
using Foundatio.Repositories;
using Foundatio.Repositories.Utility;
using Moq;
using Xunit;

namespace Exceptionless.Tests.Services;

public sealed class OAuthAuthorizationValidationTests(ITestOutputHelper output) : TestWithServices(output)
{
    private const string Resource = "http://localhost/mcp";
    private const string RedirectUri = "http://localhost/callback";
    private const string FourReadScopes = "mcp:read projects:read stacks:read events:read";
    private const string AllScopes = "mcp:read projects:read stacks:read stacks:write events:read offline_access";

    protected override void RegisterServices(IServiceCollection services, AppOptions options)
    {
        base.RegisterServices(services, options);
        services.AddSingleton(new OAuthServerOptions());
    }

    [Theory]
    [InlineData(true, null, null, true)]
    [InlineData(true, null, "current", false)]
    [InlineData(true, "CURRENT", "current", false)]
    [InlineData(false, "current", "current", false)]
    [InlineData(true, "current", "current", true)]
    public async Task ExchangeAuthorizationCodeAsync_AccountGeneration_RequiresActiveUserAndMatchingGeneration(bool isActive, string? issuedVersion, string? currentVersion, bool expectedSuccess)
    {
        // Arrange
        string verifier = new('a', 43);
        var issuedUser = new User { Id = TestConstants.UserId, AuthenticationVersion = issuedVersion };
        var currentUser = issuedUser with { IsActive = isActive, AuthenticationVersion = currentVersion };
        var users = new Mock<IUserRepository>(MockBehavior.Strict);
        users.Setup(repository => repository.GetByIdAsync(issuedUser.Id, (ICommandOptions?)null)).ReturnsAsync(currentUser);
        var applications = new Mock<IOAuthApplicationRepository>(MockBehavior.Strict);
        applications.Setup(repository => repository.GetByClientIdAsync("test-client", null))
            .ReturnsAsync(new OAuthApplication { ClientId = "test-client", RedirectUris = [RedirectUri], Scopes = [AuthorizationRoles.McpRead] });
        applications.Setup(repository => repository.AddOrganizationIdsAsync("test-client", It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CommandOptionsDescriptor<OAuthApplication>>()))
            .ReturnsAsync(1L);
        OAuthToken? storedToken = null;
        var tokens = new Mock<IOAuthTokenRepository>(MockBehavior.Strict);
        tokens.Setup(repository => repository.AddAsync(It.IsAny<OAuthToken>(), It.IsAny<CommandOptionsDescriptor<OAuthToken>>()))
            .Callback((OAuthToken token, CommandOptionsDescriptor<OAuthToken> _) => storedToken = token)
            .ReturnsAsync((OAuthToken token, CommandOptionsDescriptor<OAuthToken> _) => token);
        var service = new OAuthService(GetService<OAuthServerOptions>(), GetService<ICacheClient>(), GetService<ILockProvider>(),
            applications.Object, GetService<IOAuthClientMetadataService>(), tokens.Object, users.Object, TimeProvider, Log.CreateLogger<OAuthService>());
        string code = await service.CreateAuthorizationCodeAsync(CreateRequest(AuthorizationRoles.McpRead) with
        {
            CodeChallenge = OAuthService.CreateCodeChallenge(verifier)
        }, issuedUser, [TestConstants.OrganizationId]);
        var request = new OAuthTokenRequest
        {
            GrantType = OAuthGrantTypes.AuthorizationCode,
            ClientId = "test-client",
            Code = code,
            CodeVerifier = verifier,
            RedirectUri = RedirectUri,
            Resource = Resource
        };

        // Act
        var result = await service.ExchangeAuthorizationCodeAsync(request);

        // Assert
        Assert.Equal(expectedSuccess, result.IsSuccess);
        Assert.Equal(expectedSuccess ? null : "invalid_grant", result.Error);
        Assert.Equal(expectedSuccess, storedToken is not null);
        Assert.Equal(expectedSuccess ? issuedVersion : null, storedToken?.AuthenticationVersion);
        tokens.Verify(repository => repository.AddAsync(It.IsAny<OAuthToken>(), It.IsAny<CommandOptionsDescriptor<OAuthToken>>()), Times.Exactly(expectedSuccess ? 1 : 0));
        users.Verify(repository => repository.GetByIdAsync(issuedUser.Id, (ICommandOptions?)null), Times.Once);
        tokens.VerifyNoOtherCalls();
        users.VerifyNoOtherCalls();
    }

    [Fact]
    public void GetActiveOAuthOrganizationIds_RemovedMembership_ReturnsNoOrganizations()
    {
        // Arrange
        var user = new User { OrganizationIds = new HashSet<string>([TestConstants.OrganizationId]) };
        var token = new OAuthToken { OrganizationIds = [TestConstants.OrganizationId] };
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
            Id = TestConstants.UserId,
            EmailAddress = "member@example.test",
            Roles = new HashSet<string>(globalAdministrator ? [AuthorizationRoles.User, AuthorizationRoles.GlobalAdmin] : [AuthorizationRoles.User]),
            OrganizationIds = new HashSet<string>([TestConstants.OrganizationId])
        };
        var token = new OAuthToken
        {
            Id = TestConstants.TokenId,
            ClientId = "client-1",
            Resource = Resource,
            Scopes = writeScope ? [AuthorizationRoles.McpRead, AuthorizationRoles.StacksWrite, AuthorizationRoles.OfflineAccess] : [AuthorizationRoles.McpRead],
            OrganizationIds = [TestConstants.OrganizationId, TestConstants.OrganizationId2]
        };

        // Act
        var identity = user.ToIdentity(token);

        // Assert
        Assert.DoesNotContain(identity.Claims, claim => claim.Type == ClaimTypes.Role && claim.Value == AuthorizationRoles.GlobalAdmin);
        Assert.Equal(writeScope, identity.HasClaim(ClaimTypes.Role, AuthorizationRoles.StacksWrite));
        Assert.Equal(TestConstants.OrganizationId, identity.FindFirst(IdentityUtils.OrganizationIdsClaim)?.Value);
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

        var metadataService = new Mock<IOAuthClientMetadataService>();
        metadataService.Setup(service => service.GetClientMetadataAsync(clientId)).ReturnsAsync(metadata);

        var applications = new Mock<IOAuthApplicationRepository>();
        applications.Setup(repository => repository.AddAsync(It.IsAny<OAuthApplication>(), It.IsAny<CommandOptionsDescriptor<OAuthApplication>>()))
            .ReturnsAsync((OAuthApplication application, CommandOptionsDescriptor<OAuthApplication> _) => application);

        var options = GetService<OAuthServerOptions>();
        var cache = GetService<ICacheClient>();
        var locks = GetService<ILockProvider>();
        var tokens = GetService<IOAuthTokenRepository>();
        var users = GetService<IUserRepository>();
        var service = new OAuthService(options, cache, locks, applications.Object, metadataService.Object, tokens, users, TimeProvider, Log.CreateLogger<OAuthService>());
        var request = CreateRequest(FourReadScopes) with { ClientId = clientId };

        // Act
        var result = await service.ValidateAuthorizationRequestAsync(request, Resource, OAuthService.McpResource, narrowToClientScopes: true);

        // Assert
        Assert.Equal(expectedValid, result.IsValid);
        Assert.Equal(expectedValid ? null : "invalid_client", result.Error);
        applications.Verify(repository => repository.AddAsync(It.IsAny<OAuthApplication>(), It.IsAny<CommandOptionsDescriptor<OAuthApplication>>()),
            Times.Exactly(expectedValid ? 1 : 0));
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

    private (OAuthService Service, OAuthApplication Application) CreateService(string? scopes)
    {
        var application = new OAuthApplication
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ClientId = "test-client",
            Name = "Test Client",
            RedirectUris = [RedirectUri],
            Scopes = scopes?.Split(' ') ?? OAuthService.DefaultScopes.ToArray()
        };
        var repository = new Mock<IOAuthApplicationRepository>();
        repository.Setup(repository => repository.GetByClientIdAsync(application.ClientId, null))
            .ReturnsAsync(application);
        repository.Setup(repository => repository.GetByClientIdAsync(It.Is<string>(clientId => clientId != application.ClientId), null))
            .ReturnsAsync((OAuthApplication?)null);
        var service = new OAuthService(
            GetService<OAuthServerOptions>(),
            GetService<ICacheClient>(),
            GetService<ILockProvider>(),
            repository.Object,
            GetService<IOAuthClientMetadataService>(),
            GetService<IOAuthTokenRepository>(),
            GetService<IUserRepository>(),
            TimeProvider,
            Log.CreateLogger<OAuthService>());
        return (service, application);
    }
}
