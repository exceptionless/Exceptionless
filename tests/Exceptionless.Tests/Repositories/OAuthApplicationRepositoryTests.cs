using Exceptionless.Core.Authorization;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Tests.Utility;
using Foundatio.Repositories;
using Xunit;

namespace Exceptionless.Tests.Repositories;

public sealed class OAuthApplicationRepositoryTests : IntegrationTestsBase
{
    private static readonly string[] PublishedRedirectUris = ["http://localhost/new-callback", "http://localhost/second-callback"];
    private static readonly string[] PublishedScopes = [AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead];

    private readonly IOAuthApplicationRepository _repository;

    public OAuthApplicationRepositoryTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _repository = GetService<IOAuthApplicationRepository>();
    }

    [Fact]
    public async Task UpdateObservedMetadataAsync_SelfRegisteredApplication_UpdatesOnlyPublishedFields()
    {
        // Arrange
        var application = await _repository.AddAsync(CreateApplication());

        // Act
        bool updated = await _repository.UpdateObservedMetadataAsync(application.Id, "New published name", PublishedRedirectUris, PublishedScopes);

        // Assert
        Assert.True(updated);
        var stored = await _repository.GetByIdAsync(application.Id, o => o.Cache(false));
        Assert.NotNull(stored);
        Assert.Equal("New published name", stored.Name);
        Assert.Equal(PublishedRedirectUris, stored.RedirectUris);
        Assert.Equal(PublishedScopes, stored.Scopes);
        Assert.True(stored.UpdatedUtc > application.UpdatedUtc);
        Assert.Equal(application.ClientId, stored.ClientId);
        Assert.Equal(application.OrganizationIds, stored.OrganizationIds);
        Assert.Equal(application.Notes, stored.Notes);
        Assert.Equal(OAuthApplication.SystemUserId, stored.UpdatedByUserId);
    }

    [Theory]
    [InlineData(TestConstants.UserId, false)]
    [InlineData(OAuthApplication.SystemUserId, true)]
    public async Task UpdateObservedMetadataAsync_AdministratorEditedOrDisabled_LeavesDocumentUnchanged(string updatedByUserId, bool isDisabled)
    {
        // Arrange
        var application = CreateApplication();
        application.UpdatedByUserId = updatedByUserId;
        application.IsDisabled = isDisabled;
        await _repository.AddAsync(application);
        var before = await _repository.GetByIdAsync(application.Id, o => o.Cache(false));

        // Act
        bool updated = await _repository.UpdateObservedMetadataAsync(application.Id, "New published name", PublishedRedirectUris, PublishedScopes);

        // Assert
        Assert.False(updated);
        var after = await _repository.GetByIdAsync(application.Id, o => o.Cache(false));
        Assert.NotNull(before);
        Assert.NotNull(after);
        Assert.Equivalent(before, after, strict: true);
    }

    [Fact]
    public async Task UpdateObservedMetadataAsync_ApplicationDeleted_ReturnsFalseWithoutRecreatingIt()
    {
        // Arrange
        var application = await _repository.AddAsync(CreateApplication());
        await _repository.RemoveAsync(application);

        // Act
        bool updated = await _repository.UpdateObservedMetadataAsync(application.Id, "New published name", PublishedRedirectUris, PublishedScopes);

        // Assert
        Assert.False(updated);
        Assert.Null(await _repository.GetByIdAsync(application.Id, o => o.Cache(false)));
    }

    private static OAuthApplication CreateApplication() => new()
    {
        ClientId = "http://localhost/client.json",
        Name = "Registered application",
        RedirectUris = ["http://localhost/original-callback"],
        Scopes = [AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead],
        OrganizationIds = [TestConstants.OrganizationId],
        Notes = "Registration note",
        CreatedByUserId = OAuthApplication.SystemUserId,
        UpdatedByUserId = OAuthApplication.SystemUserId
    };
}
