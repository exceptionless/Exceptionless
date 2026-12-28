using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Foundatio.Repositories;
using Xunit;

namespace Exceptionless.Tests.Repositories;

public sealed class UserRepositoryTests : IntegrationTestsBase
{
    private readonly IUserRepository _repository;

    public UserRepositoryTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _repository = GetService<IUserRepository>();
    }

    [Fact]
    public async Task UpdateLinkedAccountDisplayAsync_AccountChangedAfterRead_PreservesNewerChanges()
    {
        // Arrange
        const string providerUserId = "shared-id";
        var snapshot = new User { EmailAddress = "linked@example.test", FullName = "Original Name", AuthenticationVersion = "initial" };
        snapshot.MarkEmailAddressVerified();
        snapshot.AddOAuthAccount("google", providerUserId, snapshot.EmailAddress);
        snapshot.AddOAuthAccount("github", providerUserId, snapshot.EmailAddress);
        await _repository.AddAsync(snapshot, o => o.ImmediateConsistency());

        var newer = await _repository.GetByIdAsync(snapshot.Id, o => o.Cache(false));
        Assert.NotNull(newer);
        newer.FullName = "Newer Name";
        newer.AuthenticationVersion = "rotated";
        newer.RemoveOAuthAccount("github", providerUserId);
        await _repository.SaveAsync(newer, o => o.ImmediateConsistency().Cache());

        // Act
        await _repository.UpdateLinkedAccountDisplayAsync(snapshot, "google", providerUserId, "Provider Name", "provider@example.test");
        await _repository.UpdateLinkedAccountDisplayAsync(snapshot, "github", providerUserId, "Provider Name", "provider@example.test");
        // Look up by email first: a cached read by ID also refreshes the email entry and would hide a stale one.
        var byEmail = await _repository.GetByEmailAddressAsync(snapshot.EmailAddress);
        var byId = await _repository.GetByIdAsync(snapshot.Id, o => o.Cache());
        var persisted = await _repository.GetByIdAsync(snapshot.Id, o => o.Cache(false));

        // Assert
        foreach (var user in new[] { persisted, byId, byEmail })
        {
            Assert.NotNull(user);
            Assert.Equal("Newer Name", user.FullName);
            Assert.Equal("rotated", user.AuthenticationVersion);
            var account = Assert.Single(user.OAuthAccounts);
            Assert.Equal("google", account.Provider);
            Assert.Equal("Provider Name", account.ExtraData.GetString("display_name"));
            Assert.Equal("provider@example.test", account.ExtraData.GetString("display_email"));
        }
    }
}
