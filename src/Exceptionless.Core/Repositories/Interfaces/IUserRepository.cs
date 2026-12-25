using Exceptionless.Core.Models;
using Foundatio.Repositories;
using Foundatio.Repositories.Models;

namespace Exceptionless.Core.Repositories;

public interface IUserRepository : ISearchableRepository<User>
{
    Task<User?> RecordProductTourAsync(User user, string stateKey, DateTime recordedUtc);
    Task UpdateLinkedAccountDisplayAsync(User user, string provider, string providerUserId, string displayName, string displayEmail);
    Task<User?> UpdateProfileAsync(User user, string? fullName, bool? emailNotificationsEnabled);
    Task<bool> SetSavedViewOrdersAsync(User user, CommandOptionsDescriptor<User>? options = null);
    Task<User?> GetByEmailAddressAsync(string emailAddress);
    Task<User?> GetByPasswordResetTokenAsync(string token);
    Task<User?> GetUserByOAuthProviderAsync(string provider, string providerUserId);
    Task<User?> GetByVerifyEmailAddressTokenAsync(string token);
    Task<FindResults<User>> GetByOrganizationIdAsync(string organizationId, CommandOptionsDescriptor<User>? options = null);
}
