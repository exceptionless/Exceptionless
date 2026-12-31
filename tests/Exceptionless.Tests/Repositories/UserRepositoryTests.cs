using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Tests.Utility;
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
    public async Task SingleUserLookups_WithMatchingValues_ReturnUser()
    {
        // Arrange
        var user = new User { EmailAddress = "lookup@example.test", FullName = "Lookup User", PasswordResetToken = "reset-token", VerifyEmailAddressToken = "verify-token", VerifyEmailAddressTokenExpiration = TimeProvider.GetUtcNow().UtcDateTime.AddDays(1) };
        user.AddOAuthAccount("github", "github-user", user.EmailAddress);
        await _repository.AddAsync(user, o => o.ImmediateConsistency());

        // Act
        var byEmail = await _repository.GetByEmailAddressAsync(" LOOKUP@example.test ");
        var byPasswordResetToken = await _repository.GetByPasswordResetTokenAsync("reset-token");
        var byVerifyEmailToken = await _repository.GetByVerifyEmailAddressTokenAsync("verify-token");
        var byLinkedAccount = await _repository.GetUserByOAuthProviderAsync("GitHub", "github-user");

        // Assert
        Assert.Equal(user.Id, byEmail?.Id);
        Assert.Equal(user.Id, byPasswordResetToken?.Id);
        Assert.Equal(user.Id, byVerifyEmailToken?.Id);
        Assert.Equal(user.Id, byLinkedAccount?.Id);
    }

    [Fact]
    public async Task SingleUserLookups_WithMissingValues_ReturnNull()
    {
        // Arrange
        // A user without tokens or links must not be found by empty values.
        var user = new User { EmailAddress = "lookup@example.test", FullName = "Lookup User" };
        user.MarkEmailAddressVerified();
        await _repository.AddAsync(user, o => o.ImmediateConsistency());

        // Act
        User?[] results =
        [
            await _repository.GetByEmailAddressAsync(" "),
            await _repository.GetByPasswordResetTokenAsync(String.Empty),
            await _repository.GetByVerifyEmailAddressTokenAsync(String.Empty),
            await _repository.GetUserByOAuthProviderAsync(String.Empty, "github-user"),
            await _repository.GetUserByOAuthProviderAsync("github", String.Empty)
        ];

        // Assert
        Assert.All(results, Assert.Null);
    }

    [Fact]
    public async Task GetByOrganizationIdAsync_WithMembers_ReturnsOnlyMembersSortedByEmail()
    {
        // Arrange
        await _repository.AddAsync([
            CreateMember("b@example.test", TestConstants.OrganizationId),
            CreateMember("a@example.test", TestConstants.OrganizationId),
            CreateMember("other@example.test", TestConstants.OrganizationId2)
        ], o => o.ImmediateConsistency());

        // Act
        var members = await _repository.GetByOrganizationIdAsync(TestConstants.OrganizationId);
        var withoutOrganization = await _repository.GetByOrganizationIdAsync(String.Empty);

        // Assert
        Assert.Equal(["a@example.test", "b@example.test"], members.Documents.Select(user => user.EmailAddress));
        Assert.Empty(withoutOrganization.Documents);
    }

    [Fact]
    public async Task GetByOrganizationIdAsync_WithCaching_Throws()
    {
        // Arrange
        const string organizationId = TestConstants.OrganizationId;

        // Act
        var exception = await Record.ExceptionAsync(async () => _ = await _repository.GetByOrganizationIdAsync(organizationId, o => o.Cache()));

        // Assert
        Assert.NotNull(exception);
        Assert.Equal("Caching of paged queries is not allowed", exception.Message);
    }

    [Fact]
    public async Task UpdateProfileAsync_WithoutChanges_DoesNotUpdateUser()
    {
        // Arrange
        var user = CreateMember("profile@example.test", TestConstants.OrganizationId);
        await _repository.AddAsync(user, o => o.ImmediateConsistency());
        TimeProvider.Advance(TimeSpan.FromMinutes(1));

        // Act
        var result = await _repository.UpdateProfileAsync(user, null, null);
        var persisted = await _repository.GetByIdAsync(user.Id, o => o.Cache(false));

        // Assert
        Assert.Same(user, result);
        Assert.NotNull(persisted);
        Assert.Equal(user.UpdatedUtc, persisted.UpdatedUtc);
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

    private static User CreateMember(string emailAddress, string organizationId)
    {
        var user = new User { EmailAddress = emailAddress, FullName = "Test User" };
        user.MarkEmailAddressVerified();
        user.OrganizationIds.Add(organizationId);
        return user;
    }
}
