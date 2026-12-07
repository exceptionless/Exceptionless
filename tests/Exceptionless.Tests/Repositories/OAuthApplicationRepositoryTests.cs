using Exceptionless.Core.Authorization;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Foundatio.Repositories;
using Xunit;

namespace Exceptionless.Tests.Repositories;

public sealed class OAuthApplicationRepositoryTests(ITestOutputHelper output, AppWebHostFactory factory) : IntegrationTestsBase(output, factory)
{
    [Fact]
    public async Task UpdateObservedMetadataAsync_ApplicationDeleted_ReturnsFalseAndDoesNotRecreateApplication()
    {
        // Arrange
        var repository = GetService<IOAuthApplicationRepository>();
        var application = await repository.AddAsync(new OAuthApplication
        {
            ClientId = "http://localhost/client.json",
            Name = "Original application",
            RedirectUris = ["http://localhost/callback"],
            Scopes = [AuthorizationRoles.McpRead],
            CreatedByUserId = OAuthApplication.SystemUserId,
            UpdatedByUserId = OAuthApplication.SystemUserId
        });
        await repository.RemoveAsync(application);
        application.Name = "Updated application";

        // Act
        bool updated = await repository.UpdateObservedMetadataAsync(application.Id, application);

        // Assert
        Assert.False(updated);
        Assert.Null(await repository.GetByIdAsync(application.Id, options => options.Cache(false)));
    }
}
