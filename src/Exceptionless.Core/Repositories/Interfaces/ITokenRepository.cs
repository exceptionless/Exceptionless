using Exceptionless.Core.Models;
using Foundatio.Repositories;
using Foundatio.Repositories.Models;

namespace Exceptionless.Core.Repositories;

public interface ITokenRepository : IRepositoryOwnedByOrganizationAndProject<Token>
{
    /// <summary>
    /// Gets a token from the cache, or null when it does not exist. Changing a token clears its cached answer. A key that is looked up while it is being created can stay unknown until the entry expires.
    /// </summary>
    Task<Token?> GetCachedAsync(string id);

    Task<FindResults<Token>> GetByTypeAndUserIdAsync(TokenType type, string userId, CommandOptionsDescriptor<Token>? options = null);
    Task<FindResults<Token>> GetByTypeAndOrganizationIdAsync(TokenType type, string organizationId, CommandOptionsDescriptor<Token>? options = null);
    Task<FindResults<Token>> GetByTypeAndProjectIdAsync(TokenType type, string projectId, CommandOptionsDescriptor<Token>? options = null);
    Task<FindResults<Token>> GetDefaultClientTokenAsync(string projectId, CommandOptionsDescriptor<Token>? options = null);
    Task<FindResults<Token>> GetByRefreshTokenAsync(string refreshToken, CommandOptionsDescriptor<Token>? options = null);
    Task<long> RemoveAllByUserIdAsync(string userId, CommandOptionsDescriptor<Token>? options = null);
}
