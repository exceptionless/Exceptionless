using Exceptionless.Core.Authorization;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Tests.Utility;
using Foundatio.Repositories;
using Xunit;

namespace Exceptionless.Tests.Repositories;

public sealed class OAuthApplicationRepositoryTests : IntegrationTestsBase
{
    private readonly IOAuthApplicationRepository _repository;

    public OAuthApplicationRepositoryTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _repository = GetService<IOAuthApplicationRepository>();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateObservedMetadataAsync_PublicMetadata_ReplacesPublishedFieldsAndClearsRejection(bool previouslyRejected)
    {
        // Arrange
        var application = CreateApplication();
        application.IsMetadataRejected = previouslyRejected;
        await _repository.AddAsync(application);
        var metadata = CreatePublishedMetadata(application.ClientId);

        // Act
        bool updated = await _repository.UpdateObservedMetadataAsync(application.Id, metadata);

        // Assert
        Assert.True(updated);
        var stored = await _repository.GetByIdAsync(application.Id, options => options.Cache(false));
        Assert.NotNull(stored);
        Assert.Equal(metadata.Name, stored.Name);
        Assert.Equal(metadata.RedirectUris, stored.RedirectUris);
        Assert.Equal(metadata.Scopes, stored.Scopes);
        Assert.False(stored.IsMetadataRejected);
        AssertRegistrationFieldsPreserved(application, stored);
    }

    [Fact]
    public async Task UpdateObservedMetadataAsync_PublicAuthenticationWithdrawn_MarksRejectedAndPreservesPublishedFields()
    {
        // Arrange
        var application = await _repository.AddAsync(CreateApplication());

        // Act
        bool updated = await _repository.UpdateObservedMetadataAsync(application.Id, null);

        // Assert
        Assert.True(updated);
        var stored = await _repository.GetByIdAsync(application.Id, options => options.Cache(false));
        Assert.NotNull(stored);
        Assert.True(stored.IsMetadataRejected);
        Assert.Equal(application.Name, stored.Name);
        Assert.Equal(application.RedirectUris, stored.RedirectUris);
        Assert.Equal(application.Scopes, stored.Scopes);
        AssertRegistrationFieldsPreserved(application, stored);
    }

    [Theory]
    [InlineData(TestConstants.UserId, false, false)]
    [InlineData(TestConstants.UserId, false, true)]
    [InlineData(OAuthApplication.SystemUserId, true, false)]
    [InlineData(OAuthApplication.SystemUserId, true, true)]
    public async Task UpdateObservedMetadataAsync_AdministratorEditedOrDisabled_ReturnsFalseAndPreservesDocument(string updatedByUserId, bool isDisabled, bool withdrawn)
    {
        // Arrange
        var application = CreateApplication();
        application.UpdatedByUserId = updatedByUserId;
        application.IsDisabled = isDisabled;
        application.IsMetadataRejected = !withdrawn;
        await _repository.AddAsync(application);
        var before = await _repository.GetByIdAsync(application.Id, options => options.Cache(false));
        var metadata = withdrawn ? null : CreatePublishedMetadata(application.ClientId);

        // Act
        bool updated = await _repository.UpdateObservedMetadataAsync(application.Id, metadata);

        // Assert
        Assert.False(updated);
        var after = await _repository.GetByIdAsync(application.Id, options => options.Cache(false));
        Assert.NotNull(before);
        Assert.NotNull(after);
        Assert.Equivalent(before, after, strict: true);
    }

    [Fact]
    public async Task UpdateObservedMetadataAsync_ApplicationDeleted_ReturnsFalseAndDoesNotRecreateApplication()
    {
        // Arrange
        var application = await _repository.AddAsync(CreateApplication());
        var otherApplication = await _repository.AddAsync(CreateApplication("http://localhost/other-client.json"));
        var before = await _repository.GetAllAsync(options => options.Cache(false));
        var metadata = CreatePublishedMetadata(application.ClientId);
        await _repository.RemoveAsync(application);

        // Act
        bool updated = await _repository.UpdateObservedMetadataAsync(application.Id, metadata);

        // Assert
        Assert.False(updated);
        Assert.Contains(before.Documents, stored => stored.Id == application.Id);
        Assert.Null(await _repository.GetByIdAsync(application.Id, options => options.Cache(false)));
        var after = await _repository.GetAllAsync(options => options.Cache(false));
        var expectedRemaining = Assert.Single(before.Documents, stored => stored.Id == otherApplication.Id);
        Assert.Equivalent(expectedRemaining, Assert.Single(after.Documents), strict: true);
    }

    private static OAuthApplication CreateApplication(string clientId = "http://localhost/client.json") => new()
    {
        ClientId = clientId,
        Name = "Registered application",
        RedirectUris = ["http://localhost/original-callback"],
        Scopes = [AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead],
        OrganizationIds = [TestConstants.OrganizationId],
        Notes = "Registration note",
        CreatedByUserId = OAuthApplication.SystemUserId,
        UpdatedByUserId = OAuthApplication.SystemUserId
    };

    private static OAuthApplication CreatePublishedMetadata(string clientId) => new()
    {
        ClientId = clientId,
        Name = "New published name",
        RedirectUris = ["http://localhost/new-callback", "http://localhost/second-callback"],
        Scopes = [AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead]
    };

    private static void AssertRegistrationFieldsPreserved(OAuthApplication original, OAuthApplication stored)
    {
        Assert.Equal(original.Id, stored.Id);
        Assert.Equal(original.ClientId, stored.ClientId);
        Assert.Equal(original.CreatedByUserId, stored.CreatedByUserId);
        Assert.Equal(original.UpdatedByUserId, stored.UpdatedByUserId);
        Assert.Equal(original.OrganizationIds, stored.OrganizationIds);
        Assert.Equal(original.Notes, stored.Notes);
        Assert.Equal(original.IsDisabled, stored.IsDisabled);
    }
}
