using System.Net;
using Exceptionless.Core.Authorization;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Repositories.Configuration;
using Exceptionless.Core.Utility;
using Exceptionless.Tests.Extensions;
using Exceptionless.Tests.Utility;
using Exceptionless.Web.Models;
using FluentRest;
using Foundatio.Repositories;
using Foundatio.Repositories.Elasticsearch.Extensions;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Exceptionless.Tests.Api.Endpoints;

public sealed class TokenEndpointTests : IntegrationTestsBase
{
    private readonly ITokenRepository _tokenRepository;
    private readonly IUserRepository _userRepository;

    public TokenEndpointTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _tokenRepository = GetService<ITokenRepository>();
        _userRepository = GetService<IUserRepository>();
    }

    protected override async Task ResetDataAsync()
    {
        await base.ResetDataAsync();
        var service = GetService<SampleDataService>();
        await service.CreateDataAsync();
    }

    [Fact]
    public async Task PostAsync_NewToken_MapsAllPropertiesToToken()
    {
        // Arrange
        var newToken = new NewToken
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            ProjectId = SampleDataService.TEST_PROJECT_ID,
            Scopes = [AuthorizationRoles.Client],
            Notes = "Mapped test token"
        };

        // Act
        var viewToken = await SendRequestAsAsync<ViewToken>(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPath("tokens")
            .Content(newToken)
            .StatusCodeShouldBeCreated()
        );

        // Assert
        Assert.NotNull(viewToken);
        Assert.NotNull(viewToken.Id);
        Assert.Equal(SampleDataService.TEST_ORG_ID, viewToken.OrganizationId);
        Assert.Equal(SampleDataService.TEST_PROJECT_ID, viewToken.ProjectId);
        Assert.Contains(AuthorizationRoles.Client, viewToken.Scopes);
        Assert.Equal("Mapped test token", viewToken.Notes);
        Assert.True(viewToken.CreatedUtc > DateTime.MinValue);

        // Verify persisted
        var token = await _tokenRepository.GetByIdAsync(viewToken.Id);
        Assert.NotNull(token);
        Assert.Equal("Mapped test token", token.Notes);
    }

    [Fact]
    public async Task PostAsync_NewToken_ReturnsAbsoluteLocation()
    {
        // Arrange
        var token = new NewToken
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            ProjectId = SampleDataService.TEST_PROJECT_ID,
            Scopes = [AuthorizationRoles.Client]
        };

        // Act
        var response = await SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPath("tokens")
            .Content(token)
            .StatusCodeShouldBeCreated()
        );

        // Assert
        Assert.NotNull(response.Headers.Location);
        Assert.True(response.Headers.Location.IsAbsoluteUri);
        Assert.Equal("localhost", response.Headers.Location.Host);
        Assert.StartsWith("/api/v2/tokens/", response.Headers.Location.AbsolutePath);

        // Token ids are case sensitive, so the location must preserve their case.
        var viewToken = await response.DeserializeAsync<ViewToken>();
        Assert.NotNull(viewToken);
        Assert.EndsWith("/" + viewToken.Id, response.Headers.Location.AbsolutePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetAsync_ExistingToken_MapsToViewToken()
    {
        // Arrange
        var newToken = new NewToken
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            ProjectId = SampleDataService.TEST_PROJECT_ID,
            Scopes = [AuthorizationRoles.Client],
            Notes = "Get test token"
        };

        var createdToken = await SendRequestAsAsync<ViewToken>(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPath("tokens")
            .Content(newToken)
            .StatusCodeShouldBeCreated()
        );

        Assert.NotNull(createdToken);

        // Act
        var viewToken = await SendRequestAsAsync<ViewToken>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("tokens", createdToken.Id)
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(viewToken);
        Assert.Equal(createdToken.Id, viewToken.Id);
        Assert.Equal(createdToken.OrganizationId, viewToken.OrganizationId);
        Assert.Equal(createdToken.ProjectId, viewToken.ProjectId);
        Assert.Equal(createdToken.Notes, viewToken.Notes);
    }

    [Fact]
    public async Task PostAsync_NewTokenWithExpiry_MapsExpiresUtc()
    {
        // Arrange
        var utcNow = new DateTimeOffset(2026, 5, 22, 14, 30, 0, TimeSpan.Zero);
        TimeProvider.SetUtcNow(utcNow);
        var expiryDate = utcNow.UtcDateTime.AddDays(30);
        var newToken = new NewToken
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            ProjectId = SampleDataService.TEST_PROJECT_ID,
            Scopes = [AuthorizationRoles.Client],
            ExpiresUtc = expiryDate
        };

        // Act
        var viewToken = await SendRequestAsAsync<ViewToken>(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPath("tokens")
            .Content(newToken)
            .StatusCodeShouldBeCreated()
        );

        // Assert
        Assert.NotNull(viewToken);
        Assert.NotNull(viewToken.ExpiresUtc);
        Assert.Equal(expiryDate, viewToken.ExpiresUtc);
    }

    [Fact]
    public async Task PreventAccessTokenForTokenActions()
    {
        var token = await SendRequestAsAsync<ViewToken>(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPath("tokens")
            .Content(new NewToken
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                ProjectId = SampleDataService.TEST_PROJECT_ID,
                Scopes = [AuthorizationRoles.Client, AuthorizationRoles.User]
            })
            .StatusCodeShouldBeCreated()
        );

        Assert.NotNull(token?.Id);
        Assert.Null(token.UserId);
        Assert.False(token.IsDisabled);
        Assert.Equal(2, token.Scopes.Count);

        await SendRequestAsync(r => r
            .Post()
            .BearerToken(token.Id)
            .AppendPath("tokens")
            .Content(new NewToken
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                ProjectId = SampleDataService.TEST_PROJECT_ID,
                Scopes = [AuthorizationRoles.Client, AuthorizationRoles.User]
            })
            .StatusCodeShouldBeForbidden()
        );

        await SendRequestAsync(r => r
            .Patch()
            .BearerToken(token.Id)
            .AppendPath($"tokens/{token.Id}")
            .Content(new UpdateToken
            {
                IsDisabled = true,
                Notes = "Disabling until next release"
            })
            .StatusCodeShouldBeForbidden()
        );

        await SendRequestAsync(r => r
            .Delete()
            .BearerToken(token.Id)
            .AppendPath($"tokens/{token.Id}")
            .StatusCodeShouldBeForbidden()
        );

    }

    [Fact]
    public async Task CanDisableApiKey()
    {
        var token = await SendRequestAsAsync<ViewToken>(r => r
           .Post()
           .AsGlobalAdminUser()
           .AppendPath("tokens")
           .Content(new NewToken
           {
               OrganizationId = SampleDataService.TEST_ORG_ID,
               ProjectId = SampleDataService.TEST_PROJECT_ID,
               Scopes = [AuthorizationRoles.Client, AuthorizationRoles.User]
           })
           .StatusCodeShouldBeCreated()
        );

        Assert.NotNull(token?.Id);
        Assert.Null(token.UserId);
        Assert.False(token.IsDisabled);
        Assert.Equal(2, token.Scopes.Count);

        var updateToken = new UpdateToken
        {
            IsDisabled = true,
            Notes = "Disabling until next release"
        };

        var updatedToken = await SendRequestAsAsync<ViewToken>(r => r
           .Patch()
           .AsTestOrganizationUser()
           .AppendPath($"tokens/{token.Id}")
           .Content(updateToken)
           .StatusCodeShouldBeOk()
        );

        Assert.NotNull(updatedToken);
        Assert.True(updatedToken.IsDisabled);
        Assert.Equal(updateToken.Notes, updatedToken.Notes);

        await SendRequestAsync(r => r
            .BearerToken(token.Id)
            .AppendPath("projects/config")
            .StatusCodeShouldBeUnauthorized()
        );

        var repository = GetService<ITokenRepository>();
        var actualToken = await repository.GetByIdAsync(token.Id);
        Assert.NotNull(actualToken);
        actualToken.IsDisabled = false;
        await repository.SaveAsync(actualToken, o => o.ImmediateConsistency());

        await SendRequestAsync(r => r
            .BearerToken(token.Id)
            .AppendPath("projects/config")
            .StatusCodeShouldBeOk()
        );
    }

    [Fact]
    public async Task SuspendingOrganizationWillDisableApiKey()
    {
        var token = await SendRequestAsAsync<ViewToken>(r => r
           .Post()
           .AsGlobalAdminUser()
           .AppendPath("tokens")
           .Content(new NewToken
           {
               OrganizationId = SampleDataService.TEST_ORG_ID,
               ProjectId = SampleDataService.TEST_PROJECT_ID,
               Scopes = [AuthorizationRoles.Client]
           })
           .StatusCodeShouldBeCreated()
        );

        Assert.NotNull(token?.Id);
        Assert.Null(token.UserId);
        Assert.False(token.IsDisabled);
        Assert.Single(token.Scopes);

        var repository = GetService<ITokenRepository>();
        var tokenRecord = await repository.GetByIdAsync(token.Id, o => o.Cache());
        Assert.NotNull(tokenRecord);

        Assert.NotNull(tokenRecord.Id);
        Assert.False(tokenRecord.IsDisabled);
        Assert.False(tokenRecord.IsSuspended);
        Assert.Single(tokenRecord.Scopes);

        await SendRequestAsync(r => r
           .Post()
           .AsGlobalAdminUser()
           .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "suspend")
           .QueryString("code", SuspensionCode.Billing)
           .StatusCodeShouldBeOk()
        );

        var actualToken = await repository.GetByIdAsync(token.Id, o => o.Cache());
        Assert.NotNull(actualToken);
        Assert.True(actualToken.IsSuspended);

        await SendRequestAsync(r => r
           .Delete()
           .AsGlobalAdminUser()
           .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "suspend")
           .StatusCodeShouldBeOk()
        );

        actualToken = await repository.GetByIdAsync(token.Id, o => o.Cache());
        Assert.NotNull(actualToken);
        Assert.False(actualToken.IsSuspended);
    }

    [Fact]
    public async Task ShouldPreventAddingUserScopeToTokenWithoutElevatedRole()
    {
        var problemDetails = await SendRequestAsAsync<ValidationProblemDetails>(r => r
           .Post()
           .AsFreeOrganizationUser()
           .AppendPath("tokens")
           .Content(new NewToken
           {
               OrganizationId = SampleDataService.TEST_ORG_ID,
               ProjectId = SampleDataService.TEST_PROJECT_ID,
               Scopes = [AuthorizationRoles.Client, AuthorizationRoles.User, AuthorizationRoles.GlobalAdmin]
           })
           .StatusCodeShouldBeUnprocessableEntity()
        );

        Assert.NotNull(problemDetails);
        Assert.Single(problemDetails.Errors);
        Assert.Contains(problemDetails.Errors, error => String.Equals(error.Key, "scopes"));
    }

    [Fact]
    public async Task PostByOrganizationAsync_EmptyBody_CreatesOrganizationScopedToken()
    {
        // Arrange - the request intentionally has no body.

        // Act
        var viewToken = await SendRequestAsAsync<ViewToken>(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "tokens")
            .StatusCodeShouldBeCreated()
        );

        // Assert
        Assert.NotNull(viewToken);
        Assert.NotNull(viewToken.Id);
        Assert.Equal(SampleDataService.TEST_ORG_ID, viewToken.OrganizationId);
        Assert.Null(viewToken.ProjectId);
        Assert.Contains(AuthorizationRoles.Client, viewToken.Scopes);

        var token = await _tokenRepository.GetByIdAsync(viewToken.Id);
        Assert.NotNull(token);
        Assert.Equal(SampleDataService.TEST_ORG_ID, token.OrganizationId);
        Assert.Null(token.ProjectId);
    }

    [Fact]
    public async Task PostByOrganizationAsync_WithUnauthorizedOrganizationId_ReturnsBadRequest()
    {
        // Arrange
        var newToken = new NewToken
        {
            OrganizationId = SampleDataService.FREE_ORG_ID,
            Scopes = [AuthorizationRoles.Client]
        };

        // Act
        var response = await SendRequestAsync(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "tokens")
            .Content(newToken)
            .StatusCodeShouldBeBadRequest()
        );

        // Assert
        Assert.NotNull(response);
    }

    [Fact]
    public async Task PostByOrganizationAsync_WithValidToken_CreatesTokenForRouteOrganization()
    {
        // Arrange
        var newToken = new NewToken
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            ProjectId = SampleDataService.TEST_PROJECT_ID,
            Scopes = [AuthorizationRoles.Client],
            Notes = "Organization helper token"
        };

        // Act
        var viewToken = await SendRequestAsAsync<ViewToken>(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "tokens")
            .Content(newToken)
            .StatusCodeShouldBeCreated()
        );

        // Assert
        Assert.NotNull(viewToken);
        Assert.NotNull(viewToken.Id);
        Assert.Equal(SampleDataService.TEST_ORG_ID, viewToken.OrganizationId);
        Assert.Equal(SampleDataService.TEST_PROJECT_ID, viewToken.ProjectId);
        Assert.Equal("Organization helper token", viewToken.Notes);
        Assert.Contains(AuthorizationRoles.Client, viewToken.Scopes);

        var token = await _tokenRepository.GetByIdAsync(viewToken.Id);
        Assert.NotNull(token);
        Assert.Equal(SampleDataService.TEST_ORG_ID, token.OrganizationId);
        Assert.Equal(SampleDataService.TEST_PROJECT_ID, token.ProjectId);
    }

    [Fact]
    public async Task PostByProjectAsync_WithTokenAuth_ReturnsForbidden()
    {
        // Arrange
        const string apiKey = SampleDataService.TEST_API_KEY;
        var newToken = new NewToken { Scopes = [AuthorizationRoles.Client] };

        // Act
        var response = await SendRequestAsync(r => r
            .Post()
            .BearerToken(apiKey)
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, "tokens")
            .Content(newToken)
            .StatusCodeShouldBeForbidden()
        );

        // Assert
        Assert.NotNull(response);
    }

    [Fact]
    public async Task PostByProjectAsync_WithValidProject_CreatesProjectScopedToken()
    {
        // Arrange
        var newToken = new NewToken
        {
            OrganizationId = SampleDataService.FREE_ORG_ID,
            ProjectId = SampleDataService.FREE_PROJECT_ID,
            Scopes = [AuthorizationRoles.Client],
            Notes = "Project helper token"
        };

        // Act
        var viewToken = await SendRequestAsAsync<ViewToken>(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, "tokens")
            .Content(newToken)
            .StatusCodeShouldBeCreated()
        );

        // Assert
        Assert.NotNull(viewToken);
        Assert.NotNull(viewToken.Id);
        Assert.Equal(SampleDataService.TEST_ORG_ID, viewToken.OrganizationId);
        Assert.Equal(SampleDataService.TEST_PROJECT_ID, viewToken.ProjectId);
        Assert.Equal("Project helper token", viewToken.Notes);
        Assert.Contains(AuthorizationRoles.Client, viewToken.Scopes);

        var token = await _tokenRepository.GetByIdAsync(viewToken.Id);
        Assert.NotNull(token);
        Assert.Equal(SampleDataService.TEST_ORG_ID, token.OrganizationId);
        Assert.Equal(SampleDataService.TEST_PROJECT_ID, token.ProjectId);
    }

    [Fact]
    public async Task PostByProjectAsync_WithSourceMapsWriteScope_CreatesProjectScopedToken()
    {
        var viewToken = await SendRequestAsAsync<ViewToken>(request => request
            .Post()
            .AsTestOrganizationUser()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, "tokens")
            .Content(new NewToken
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                ProjectId = SampleDataService.TEST_PROJECT_ID,
                Scopes = [AuthorizationRoles.SourceMapsWrite],
                Notes = "Source map deployment"
            })
            .StatusCodeShouldBeCreated());

        Assert.NotNull(viewToken);
        Assert.Equal(SampleDataService.TEST_ORG_ID, viewToken.OrganizationId);
        Assert.Equal(SampleDataService.TEST_PROJECT_ID, viewToken.ProjectId);
        Assert.Equal([AuthorizationRoles.SourceMapsWrite], viewToken.Scopes);
    }

    [Fact]
    public async Task PostByOrganizationAsync_WithSourceMapsWriteScope_ReturnsValidationError()
    {
        var problemDetails = await SendRequestAsAsync<ValidationProblemDetails>(request => request
            .Post()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "tokens")
            .Content(new NewToken
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                Scopes = [AuthorizationRoles.SourceMapsWrite]
            })
            .StatusCodeShouldBeUnprocessableEntity());

        Assert.NotNull(problemDetails);
        Assert.Contains(problemDetails.Errors, error => error.Key.Equals("project_id", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task PostAsync_WithProjectFromUnauthorizedOrganization_ReturnsValidationError()
    {
        // Arrange
        var newToken = new NewToken
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            ProjectId = SampleDataService.FREE_PROJECT_ID,
            Scopes = [AuthorizationRoles.Client]
        };

        // Act
        var problemDetails = await SendRequestAsAsync<ValidationProblemDetails>(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPath("tokens")
            .Content(newToken)
            .StatusCodeShouldBeUnprocessableEntity()
        );

        // Assert
        Assert.NotNull(problemDetails);
        Assert.Contains(problemDetails.Errors, error => error.Key.Equals("project_id", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task PostAsync_WithMismatchedOrgAndProjectId_UsesProjectOrganization()
    {
        // Arrange - Global admin creates token with wrong org but valid project
        // The system should overwrite OrganizationId to match the project's actual org
        var newToken = new NewToken
        {
            OrganizationId = SampleDataService.FREE_ORG_ID,
            ProjectId = SampleDataService.TEST_PROJECT_ID,
            Scopes = [AuthorizationRoles.Client]
        };

        // Act
        var viewToken = await SendRequestAsAsync<ViewToken>(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPath("tokens")
            .Content(newToken)
            .StatusCodeShouldBeCreated()
        );

        // Assert - OrganizationId should be overwritten to match the project's org
        Assert.NotNull(viewToken);
        Assert.Equal(SampleDataService.TEST_ORG_ID, viewToken.OrganizationId);
        Assert.Equal(SampleDataService.TEST_PROJECT_ID, viewToken.ProjectId);
    }

    [Fact]
    public async Task PostAsync_WithDefaultProjectIdAndProjectId_ClearsDefaultProject()
    {
        // Arrange
        var newToken = new NewToken
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            ProjectId = SampleDataService.TEST_PROJECT_ID,
            DefaultProjectId = SampleDataService.TEST_PROJECT_ID,
            Scopes = [AuthorizationRoles.Client]
        };

        // Act
        var viewToken = await SendRequestAsAsync<ViewToken>(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPath("tokens")
            .Content(newToken)
            .StatusCodeShouldBeCreated()
        );

        // Assert
        Assert.NotNull(viewToken);
        Assert.Equal(SampleDataService.TEST_PROJECT_ID, viewToken.ProjectId);
        Assert.Null(viewToken.DefaultProjectId);

        var token = await _tokenRepository.GetByIdAsync(viewToken.Id);
        Assert.NotNull(token);
        Assert.Null(token.DefaultProjectId);
    }

    [Fact]
    public async Task PostAsync_WithoutProjectId_ReturnsBadRequest()
    {
        // Arrange
        var newToken = new NewToken
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            DefaultProjectId = SampleDataService.TEST_PROJECT_ID,
            Scopes = [AuthorizationRoles.Client]
        };

        // Act
        var problemDetails = await SendRequestAsAsync<ValidationProblemDetails>(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPath("tokens")
            .Content(newToken)
            .StatusCodeShouldBeBadRequest()
        );

        // Assert
        Assert.NotNull(problemDetails);
        Assert.Contains(problemDetails.Errors, error => error.Key.Equals("project_id", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task PostAsync_WithInvalidOrganizationIdFormat_ReturnsValidationError()
    {
        // Arrange
        var newToken = new NewToken
        {
            OrganizationId = "invalid-org-id",
            Scopes = [AuthorizationRoles.Client]
        };

        // Act
        var problemDetails = await SendRequestAsAsync<ValidationProblemDetails>(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPath("tokens")
            .Content(newToken)
            .StatusCodeShouldBeUnprocessableEntity()
        );

        // Assert
        Assert.NotNull(problemDetails);
        Assert.Contains(problemDetails.Errors, error => error.Key.Equals("organization_id", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task PostAsync_WithInvalidProjectIdFormat_ReturnsValidationError()
    {
        // Arrange
        var newToken = new NewToken
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            ProjectId = "invalid-project-id",
            Scopes = [AuthorizationRoles.Client]
        };

        // Act
        var problemDetails = await SendRequestAsAsync<ValidationProblemDetails>(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPath("tokens")
            .Content(newToken)
            .StatusCodeShouldBeUnprocessableEntity()
        );

        // Assert
        Assert.NotNull(problemDetails);
        Assert.Contains(problemDetails.Errors, error => error.Key.Equals("project_id", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task DeleteAsync_ExistingToken_ReturnsAccepted()
    {
        // Arrange
        var createdToken = await SendRequestAsAsync<ViewToken>(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPath("tokens")
            .Content(new NewToken
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                ProjectId = SampleDataService.TEST_PROJECT_ID,
                Scopes = [AuthorizationRoles.Client],
                Notes = "Token to delete"
            })
            .StatusCodeShouldBeCreated()
        );

        Assert.NotNull(createdToken);

        // Act
        await SendRequestAsync(r => r
            .Delete()
            .AsGlobalAdminUser()
            .AppendPaths("tokens", createdToken.Id)
            .StatusCodeShouldBeAccepted()
        );

        // Assert
        await RefreshDataAsync();
        var deletedToken = await _tokenRepository.GetByIdAsync(createdToken.Id);
        Assert.Null(deletedToken);
    }

    [Fact]
    public async Task DeleteAsync_WithAnotherUsersToken_ReturnsBadRequestProblemDetails()
    {
        // Arrange
        var otherUser = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_USER_EMAIL);
        Assert.NotNull(otherUser);
        var utcNow = TimeProvider.GetUtcNow().UtcDateTime;

        var token = new Token
        {
            Id = StringExtensions.GetNewToken(),
            OrganizationId = SampleDataService.TEST_ORG_ID,
            UserId = otherUser.Id,
            Type = TokenType.Access,
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        };
        await _tokenRepository.AddAsync(token, options => options.ImmediateConsistency());

        // Act
        var problemDetails = await SendRequestAsAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>(request => request
            .Delete()
            .AsTestOrganizationUser()
            .AppendPaths("tokens", token.Id)
            .StatusCodeShouldBeBadRequest()
        );

        // Assert
        Assert.NotNull(problemDetails);
        Assert.Equal(StatusCodes.Status400BadRequest, problemDetails.Status);
        Assert.Equal("Can only delete tokens created by you.", problemDetails.Title);
        Assert.NotNull(await _tokenRepository.GetByIdAsync(token.Id));
    }

    [Fact]
    public Task DeleteAsync_NonExistentToken_ReturnsNotFound()
    {
        return SendRequestAsync(r => r
            .Delete()
            .AsGlobalAdminUser()
            .AppendPaths("tokens", "000000000000000000000000")
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public async Task DeleteAsync_WithTokenAuth_ReturnsForbidden()
    {
        // Arrange
        var createdToken = await SendRequestAsAsync<ViewToken>(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPath("tokens")
            .Content(new NewToken
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                ProjectId = SampleDataService.TEST_PROJECT_ID,
                Scopes = [AuthorizationRoles.Client]
            })
            .StatusCodeShouldBeCreated()
        );

        Assert.NotNull(createdToken);

        // Act
        await SendRequestAsync(r => r
            .Delete()
            .BearerToken(createdToken.Id)
            .AppendPaths("tokens", createdToken.Id)
            .StatusCodeShouldBeForbidden()
        );

        // Assert - token should still exist
        var token = await _tokenRepository.GetByIdAsync(createdToken.Id);
        Assert.NotNull(token);
    }

    [Fact]
    public async Task GetByOrganizationAsync_ExistingOrganization_ReturnsTokens()
    {
        // Arrange - create a token in the test org
        var createdToken = await SendRequestAsAsync<ViewToken>(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPath("tokens")
            .Content(new NewToken
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                ProjectId = SampleDataService.TEST_PROJECT_ID,
                Scopes = [AuthorizationRoles.Client],
                Notes = "Org listing token"
            })
            .StatusCodeShouldBeCreated()
        );

        Assert.NotNull(createdToken);

        // Act
        var tokens = await SendRequestAsAsync<List<ViewToken>>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "tokens")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(tokens);
        Assert.NotEmpty(tokens);
        Assert.Contains(tokens, t => t.Id == createdToken.Id);
        Assert.All(tokens, t => Assert.Equal(SampleDataService.TEST_ORG_ID, t.OrganizationId));
    }

    [Fact]
    public Task GetByOrganizationAsync_NonExistentOrganizationId_ReturnsEmptyList()
    {
        // GlobalAdmin can access any organization, so an unknown org ID returns empty list
        return SendRequestAsync(r => r
            .AsGlobalAdminUser()
            .AppendPaths("organizations", "000000000000000000000000", "tokens")
            .StatusCodeShouldBeOk()
        );
    }

    [Fact]
    public Task GetByOrganizationAsync_WithTokenAuth_ReturnsForbidden()
    {
        return SendRequestAsync(r => r
            .BearerToken(SampleDataService.TEST_API_KEY)
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "tokens")
            .StatusCodeShouldBeForbidden()
        );
    }

    [Fact]
    public async Task GetByProjectAsync_ExistingProject_ReturnsTokens()
    {
        // Arrange
        var createdToken = await SendRequestAsAsync<ViewToken>(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPath("tokens")
            .Content(new NewToken
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                ProjectId = SampleDataService.TEST_PROJECT_ID,
                Scopes = [AuthorizationRoles.Client],
                Notes = "Project listing token"
            })
            .StatusCodeShouldBeCreated()
        );

        Assert.NotNull(createdToken);

        // Act
        var tokens = await SendRequestAsAsync<List<ViewToken>>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, "tokens")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(tokens);
        Assert.NotEmpty(tokens);
        Assert.Contains(tokens, t => t.Id == createdToken.Id);
        Assert.All(tokens, t => Assert.Equal(SampleDataService.TEST_PROJECT_ID, t.ProjectId));
    }

    [Fact]
    public Task GetByProjectAsync_InvalidProjectId_ReturnsNotFound()
    {
        return SendRequestAsync(r => r
            .AsGlobalAdminUser()
            .AppendPaths("projects", "000000000000000000000000", "tokens")
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public Task GetByProjectAsync_WithTokenAuth_ReturnsForbidden()
    {
        return SendRequestAsync(r => r
            .BearerToken(SampleDataService.TEST_API_KEY)
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, "tokens")
            .StatusCodeShouldBeForbidden()
        );
    }

    [Fact]
    public async Task GetDefaultTokenAsync_ExistingProject_ReturnsToken()
    {
        // Act
        var token = await SendRequestAsAsync<ViewToken>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, "tokens", "default")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(token);
        Assert.Equal(SampleDataService.TEST_PROJECT_ID, token.ProjectId);
        Assert.Equal(SampleDataService.TEST_ORG_ID, token.OrganizationId);
    }

    [Fact]
    public Task GetDefaultTokenAsync_InvalidProjectId_ReturnsNotFound()
    {
        return SendRequestAsync(r => r
            .AsGlobalAdminUser()
            .AppendPaths("projects", "000000000000000000000000", "tokens", "default")
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public Task GetDefaultTokenAsync_WithTokenAuth_ReturnsForbidden()
    {
        return SendRequestAsync(r => r
            .BearerToken(SampleDataService.TEST_API_KEY)
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, "tokens", "default")
            .StatusCodeShouldBeForbidden()
        );
    }

    [Fact]
    public async Task PatchAsync_UpdateNotes_ChangesNotesOnly()
    {
        // Arrange
        var createdToken = await SendRequestAsAsync<ViewToken>(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPath("tokens")
            .Content(new NewToken
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                ProjectId = SampleDataService.TEST_PROJECT_ID,
                Scopes = [AuthorizationRoles.Client],
                Notes = "Original notes"
            })
            .StatusCodeShouldBeCreated()
        );

        Assert.NotNull(createdToken);
        Assert.False(createdToken.IsDisabled);

        // Act
        var updatedToken = await SendRequestAsAsync<ViewToken>(r => r
            .Patch()
            .AsGlobalAdminUser()
            .AppendPaths("tokens", createdToken.Id)
            .Content(new UpdateToken { Notes = "Updated notes" })
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(updatedToken);
        Assert.Equal("Updated notes", updatedToken.Notes);
        Assert.False(updatedToken.IsDisabled);

        // Verify persisted
        var token = await _tokenRepository.GetByIdAsync(createdToken.Id);
        Assert.NotNull(token);
        Assert.Equal("Updated notes", token.Notes);
        Assert.False(token.IsDisabled);
    }

    [Fact]
    public async Task PatchAsync_DisableToken_ChangesIsDisabledOnly()
    {
        // Arrange
        var createdToken = await SendRequestAsAsync<ViewToken>(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPath("tokens")
            .Content(new NewToken
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                ProjectId = SampleDataService.TEST_PROJECT_ID,
                Scopes = [AuthorizationRoles.Client],
                Notes = "Keep these notes"
            })
            .StatusCodeShouldBeCreated()
        );

        Assert.NotNull(createdToken);

        // Act
        var updatedToken = await SendRequestAsAsync<ViewToken>(r => r
            .Patch()
            .AsGlobalAdminUser()
            .AppendPaths("tokens", createdToken.Id)
            .Content(new UpdateToken { IsDisabled = true })
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(updatedToken);
        Assert.True(updatedToken.IsDisabled);
        Assert.Equal("Keep these notes", updatedToken.Notes);

        // Verify persisted
        var token = await _tokenRepository.GetByIdAsync(createdToken.Id);
        Assert.NotNull(token);
        Assert.True(token.IsDisabled);
        Assert.Equal("Keep these notes", token.Notes);
    }

    [Fact]
    public Task PatchAsync_NonExistentToken_ReturnsNotFound()
    {
        return SendRequestAsync(r => r
            .Patch()
            .AsGlobalAdminUser()
            .AppendPaths("tokens", "000000000000000000000000")
            .Content(new UpdateToken { Notes = "Does not exist" })
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public async Task PatchAsync_WithTokenAuth_ReturnsForbidden()
    {
        // Arrange
        var createdToken = await SendRequestAsAsync<ViewToken>(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPath("tokens")
            .Content(new NewToken
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                ProjectId = SampleDataService.TEST_PROJECT_ID,
                Scopes = [AuthorizationRoles.Client],
                Notes = "Should not change"
            })
            .StatusCodeShouldBeCreated()
        );

        Assert.NotNull(createdToken);

        // Act
        await SendRequestAsync(r => r
            .Patch()
            .BearerToken(createdToken.Id)
            .AppendPaths("tokens", createdToken.Id)
            .Content(new UpdateToken { Notes = "Hacked" })
            .StatusCodeShouldBeForbidden()
        );

        // Assert - token should not be changed
        var token = await _tokenRepository.GetByIdAsync(createdToken.Id);
        Assert.NotNull(token);
        Assert.Equal("Should not change", token.Notes);
    }

    [Fact]
    public async Task GetProjectConfigAsync_TokenAddedAfterRejection_AcceptsToken()
    {
        // Arrange
        string id = StringExtensions.GetNewToken();
        await SendRequestAsync(r => r
            .BearerToken(id)
            .AppendPaths("projects", "config")
            .StatusCodeShouldBeUnauthorized());
        var utcNow = TimeProvider.GetUtcNow().UtcDateTime;
        await _tokenRepository.AddAsync(new Token
        {
            Id = id,
            OrganizationId = SampleDataService.TEST_ORG_ID,
            ProjectId = SampleDataService.TEST_PROJECT_ID,
            Type = TokenType.Access,
            Scopes = [AuthorizationRoles.Client],
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        });

        // Act
        var configuration = await SendRequestAsAsync<ClientConfiguration>(r => r
            .BearerToken(id)
            .AppendPaths("projects", "config")
            .StatusCodeShouldBeOk());

        // Assert
        Assert.NotNull(configuration);
    }

    [Fact]
    public async Task GetProjectConfigAsync_TokenIsRelativePath_ReturnsUnauthorized()
    {
        // Arrange
        const string token = ".."; // Changes the path of the Elasticsearch request, so the answer is not about a token.

        // Act
        var response = await SendRequestAsync(r => r
            .BearerToken(token)
            .AppendPaths("projects", "config")
            .StatusCodeShouldBeUnauthorized());

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetProjectConfigAsync_TokenUsedWhileIndexIsMissing_AcceptsTokenWhenIndexIsBack()
    {
        // Arrange
        var tokenData = GetService<TokenData>();
        var token = tokenData.GenerateToken(generateId: true, organizationId: SampleDataService.TEST_ORG_ID, projectId: SampleDataService.TEST_PROJECT_ID);
        token.Scopes.Add(AuthorizationRoles.Client);
        await _tokenRepository.AddAsync(token);
        var elasticConfiguration = GetService<ExceptionlessElasticConfiguration>();
        var tokenIndex = elasticConfiguration.Tokens;
        var aliasRemoved = await elasticConfiguration.Client.Indices.DeleteAliasAsync(tokenIndex.VersionedName, tokenIndex.Name, TestCancellationToken);
        _logger.LogRequest(aliasRemoved);
        try
        {
            await SendRequestAsync(r => r
                .BearerToken(token.Id)
                .AppendPaths("projects", "config")
                .StatusCodeShouldBeUnauthorized());
            await _tokenRepository.GetByIdAsync(token.Id, o => o.Cache()); // Other code also caches that the token does not exist.
        }
        finally
        {
            var aliasRestored = await elasticConfiguration.Client.Indices.PutAliasAsync(tokenIndex.VersionedName, tokenIndex.Name, CancellationToken.None);
            _logger.LogRequest(aliasRestored);
        }

        // Act
        var configuration = await SendRequestAsAsync<ClientConfiguration>(r => r
            .BearerToken(token.Id)
            .AppendPaths("projects", "config")
            .StatusCodeShouldBeOk());

        // Assert
        Assert.NotNull(configuration);
    }

    [Theory]
    [InlineData(1, true, HttpStatusCode.OK)]
    [InlineData(-1, true, HttpStatusCode.Unauthorized)] // Expired
    [InlineData(1, false, HttpStatusCode.Unauthorized)] // The user was deleted
    public async Task GetCurrentUserAsync_UserToken_NeedsValidDateAndUser(int expiresInMinutes, bool userExists, HttpStatusCode expectedStatus)
    {
        // Arrange
        var user = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_USER_EMAIL);
        Assert.NotNull(user);
        var utcNow = TimeProvider.GetUtcNow().UtcDateTime;
        var token = await _tokenRepository.AddAsync(new Token
        {
            Id = StringExtensions.GetNewToken(),
            UserId = userExists ? user.Id : "000000000000000000000000",
            AuthenticationVersion = user.AuthenticationVersion,
            Type = TokenType.Authentication,
            Scopes = [AuthorizationRoles.User],
            ExpiresUtc = utcNow.AddMinutes(expiresInMinutes),
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        });

        // Act
        using var response = await SendRequestAsync(r => r
            .BearerToken(token.Id)
            .AppendPaths("users", "me")
            .ExpectedStatus(expectedStatus));

        // Assert
        Assert.Equal(expectedStatus, response.StatusCode);
    }
}
