using Elastic.Clients.Elasticsearch;
using Exceptionless.Core.Authorization;
using Exceptionless.Core.Messaging.Models;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories.Configuration;
using Exceptionless.Core.Validation;
using Foundatio.Repositories;
using Foundatio.Repositories.Elasticsearch.Extensions;
using Foundatio.Repositories.Exceptions;
using Foundatio.Repositories.Models;
using Token = Exceptionless.Core.Models.Token;

namespace Exceptionless.Core.Repositories;

public class TokenRepository : RepositoryOwnedByOrganizationAndProject<Token>, ITokenRepository
{
    public TokenRepository(ExceptionlessElasticConfiguration configuration, MiniValidationValidator validator, AppOptions options)
        : base(configuration.Tokens, validator, options)
    {
        DefaultConsistency = Consistency.Immediate;
    }

    public async Task<Token?> GetCachedAsync(string id)
    {
        // GetByIdAsync ignores a cached answer that a token does not exist, so it would ask Elasticsearch every time.
        // The result is used to sign in, so never return the token of an entry with another id.
        var cachedHits = await GetCachedFindHit(new CommandOptions().CacheKey(id));
        var cachedHit = cachedHits?.FirstOrDefault(h => String.Equals(h.Id, id, StringComparison.Ordinal));

        // GetByIdAsync also caches that a token does not exist when the index is missing. Only an answer from the index has an index name.
        if (cachedHit is not null && (cachedHit.Document is not null || cachedHit.GetIndex() is not null))
            return cachedHit.Document;

        var response = await _client.GetAsync<Token>(new GetRequest(ElasticIndex.GetIndex(id), id));
        _logger.LogRequest(response);

        // Only an answer from the index repeats the id. Without it the token may exist, so cache nothing.
        if (!String.Equals(response.Id, id, StringComparison.Ordinal))
        {
            if (response.IsValidResponse || response.ApiCallDetails.HttpStatusCode is 404)
                return null;

            throw new DocumentException($"Error getting token: {response.ElasticsearchServerError?.Error?.Reason ?? "No response"}", response.ApiCallDetails.OriginalException);
        }

        await AddDocumentsToCacheAsync(response.ToFindHit(), ConfigureOptions(null), isDirtyRead: false);
        return response.Source;
    }

    public Task<FindResults<Token>> GetByTypeAndUserIdAsync(TokenType type, string userId, CommandOptionsDescriptor<Token>? options = null)
    {
        return FindAsync(q => q.FieldEquals(t => t.UserId, userId).FieldEquals(t => t.Type, (int)type).Sort(f => f.CreatedUtc), options);
    }

    public Task<FindResults<Token>> GetByTypeAndOrganizationIdAsync(TokenType type, string organizationId, CommandOptionsDescriptor<Token>? options = null)
    {
        return FindAsync(q => q
            .Organization(organizationId)
            .FieldEquals(t => t.Type, (int)type)
            .Sort(f => f.CreatedUtc), options);
    }

    public Task<FindResults<Token>> GetByTypeAndProjectIdAsync(TokenType type, string projectId, CommandOptionsDescriptor<Token>? options = null)
    {
        return FindAsync(q => q
            .FieldOr(g => g
                .FieldEquals(t => t.ProjectId, projectId)
                .FieldEquals(t => t.DefaultProjectId, projectId))
            .FieldEquals(t => t.Type, (int)type)
            .Sort(f => f.CreatedUtc), options);
    }

    public Task<FindResults<Token>> GetDefaultClientTokenAsync(string projectId, CommandOptionsDescriptor<Token>? options = null)
    {
        return FindAsync(q => q
            .FieldOr(g => g
                .FieldEquals(t => t.ProjectId, projectId)
                .FieldEquals(t => t.DefaultProjectId, projectId))
            .FieldEquals(t => t.Type, (int)TokenType.Access)
            .FieldOr(g => g
                .FieldEquals(t => t.Scopes, AuthorizationRoles.Client)
                .FieldEquals(t => t.Scopes, null!))
            .Sort(f => f.CreatedUtc), options);
    }

    public Task<FindResults<Token>> GetByRefreshTokenAsync(string refreshToken, CommandOptionsDescriptor<Token>? options = null)
    {
        return FindAsync(q => q.FieldEquals(t => t.Refresh, refreshToken).SortDescending(f => f.CreatedUtc), options);
    }

    public override Task<FindResults<Token>> GetByProjectIdAsync(string projectId, CommandOptionsDescriptor<Token>? options = null)
    {
        return FindAsync(q => q
            .FieldOr(g => g
                .FieldEquals(t => t.ProjectId, projectId)
                .FieldEquals(t => t.DefaultProjectId, projectId))
            .Sort(f => f.CreatedUtc), options);
    }

    public Task<long> RemoveAllByUserIdAsync(string userId, CommandOptionsDescriptor<Token>? options = null)
    {
        return RemoveAllAsync(q => q.FieldEquals(t => t.UserId, userId), options);
    }

    protected override Task InvalidateCacheAsync(IReadOnlyCollection<ModifiedDocument<Token>> documents, ChangeType? changeType = null)
    {
        // The base class keeps the entries of added documents, but GetCachedAsync may have cached that a token does not exist.
        // Without a change type it also clears the entries of added documents.
        return base.InvalidateCacheAsync(documents);
    }

    protected override Task PublishChangeTypeMessageAsync(ChangeType changeType, Token? document, IDictionary<string, object?>? data = null, TimeSpan? delay = null)
    {
        var items = new Foundatio.Utility.DataDictionary(data ?? new Dictionary<string, object?>())
        {
            { ExtendedEntityChanged.KnownKeys.IsAuthenticationToken, TokenType.Authentication == document?.Type },
            { ExtendedEntityChanged.KnownKeys.UserId, document?.UserId },
        };

        return PublishMessageAsync(CreateEntityChanged(changeType, document?.OrganizationId, document?.ProjectId ?? document?.DefaultProjectId, null, document?.Id, items), delay);
    }
}
