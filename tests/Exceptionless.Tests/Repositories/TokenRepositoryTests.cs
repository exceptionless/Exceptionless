using Exceptionless.Core.Authorization;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Repositories.Configuration;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Repositories;
using Foundatio.Repositories.Elasticsearch.Extensions;
using Foundatio.Repositories.Exceptions;
using Foundatio.Repositories.Models;
using Xunit;
using Token = Exceptionless.Core.Models.Token;

namespace Exceptionless.Tests.Repositories;

public sealed class TokenRepositoryTests : IntegrationTestsBase
{
    private readonly InMemoryCacheClient _cache;
    private readonly ITokenRepository _repository;
    private readonly TokenData _tokenData;

    public TokenRepositoryTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _cache = (InMemoryCacheClient)GetService<ICacheClient>();
        _repository = GetService<ITokenRepository>();
        _tokenData = GetService<TokenData>();
    }

    [Fact]
    public async Task GetCachedAsync_UnknownTokenIsCached_DoesNotLoadAgain()
    {
        // Arrange
        string id = StringExtensions.GetNewToken();
        await _repository.GetCachedAsync(id);
        long writes = _cache.Writes;

        // Act
        var token = await _repository.GetCachedAsync(id);

        // Assert
        Assert.Null(token);
        Assert.Equal(writes, _cache.Writes);
    }

    [Fact]
    public async Task GetCachedAsync_FiveMinutesAfterFirstLookup_LoadsAgain()
    {
        // Arrange
        string id = StringExtensions.GetNewToken();
        await _repository.GetCachedAsync(id);
        TimeProvider.Advance(TimeSpan.FromMinutes(4));
        await _repository.GetCachedAsync(id);
        TimeProvider.Advance(TimeSpan.FromMinutes(2));
        long writes = _cache.Writes;

        // Act
        var token = await _repository.GetCachedAsync(id);

        // Assert
        Assert.Null(token);
        Assert.True(_cache.Writes > writes);
    }

    [Fact]
    public async Task GetCachedAsync_ElasticsearchFails_ThrowsAndCachesNothing()
    {
        // Arrange
        var token = await AddTokenAsync();
        var elasticConfiguration = GetService<ExceptionlessElasticConfiguration>();
        string otherIndex = elasticConfiguration.WebHooks.VersionedName;
        long writes = _cache.Writes;
        // Elasticsearch rejects a lookup by id when the alias has two indexes.
        var aliasAdded = await elasticConfiguration.Client.Indices.PutAliasAsync(otherIndex, elasticConfiguration.Tokens.Name, TestCancellationToken);
        _logger.LogRequest(aliasAdded);

        // Act
        Exception? exception;
        try
        {
            exception = await Record.ExceptionAsync(async () => { await _repository.GetCachedAsync(token.Id); });
        }
        finally
        {
            var aliasRemoved = await elasticConfiguration.Client.Indices.DeleteAliasAsync(otherIndex, elasticConfiguration.Tokens.Name, CancellationToken.None);
            _logger.LogRequest(aliasRemoved);
        }

        // Assert
        Assert.IsType<DocumentException>(exception);
        Assert.Equal(writes, _cache.Writes);
    }

    [Fact]
    public async Task GetCachedAsync_CacheEntryHoldsOtherToken_ReturnsNull()
    {
        // Arrange
        var otherToken = await AddTokenAsync();
        string id = StringExtensions.GetNewToken();
        await _repository.FindOneAsync(q => q.Id(otherToken.Id), o => o.Cache(id));

        // Act
        var token = await _repository.GetCachedAsync(id);

        // Assert
        Assert.Null(token);
    }

    [Fact]
    public async Task GetCachedAsync_CachedTokenIsRemoved_ReturnsNull()
    {
        // Arrange
        var token = await AddTokenAsync();
        await _repository.GetCachedAsync(token.Id);
        await _repository.RemoveAsync(token.Id);

        // Act
        var removedToken = await _repository.GetCachedAsync(token.Id);

        // Assert
        Assert.Null(removedToken);
    }

    [Fact]
    public async Task GetCachedAsync_TokensOfProjectAreRemoved_ReturnsNull()
    {
        // Arrange
        var token = await AddTokenAsync();
        await _repository.GetCachedAsync(token.Id);
        await _repository.RemoveAllByProjectIdAsync(token.OrganizationId, token.ProjectId);

        // Act
        var removedToken = await _repository.GetCachedAsync(token.Id);

        // Assert
        Assert.Null(removedToken);
    }

    [Fact]
    public async Task GetCachedAsync_SuspendedTokensOfOrganizationAreEnabledAgain_ReturnsEnabledToken()
    {
        // Arrange
        var token = await AddTokenAsync(isSuspended: true);
        await _repository.GetCachedAsync(token.Id);
        await _repository.PatchAllAsync(q => q.Organization(token.OrganizationId), new PartialPatch(new { is_suspended = false }));

        // Act
        var enabledToken = await _repository.GetCachedAsync(token.Id);

        // Assert
        Assert.NotNull(enabledToken);
        Assert.False(enabledToken.IsSuspended);
    }

    [Fact]
    public async Task GetAndRemoveByProjectIdOrDefaultProjectIdAsync()
    {
        var utcNow = DateTime.UtcNow;
        await _repository.AddAsync(new List<Token> {
                new() { OrganizationId = TestConstants.OrganizationId, CreatedUtc = utcNow, UpdatedUtc = utcNow, Id = StringExtensions.GetNewToken() },
                new() { OrganizationId = TestConstants.OrganizationId, ProjectId = TestConstants.ProjectId, CreatedUtc = utcNow, UpdatedUtc = utcNow, Id = StringExtensions.GetNewToken() },
                new() { OrganizationId = TestConstants.OrganizationId, ProjectId = TestConstants.ProjectIdWithNoRoles, CreatedUtc = utcNow, UpdatedUtc = utcNow, Id = StringExtensions.GetNewToken() },
                new() { OrganizationId = TestConstants.OrganizationId, DefaultProjectId = TestConstants.ProjectId, CreatedUtc = utcNow, UpdatedUtc = utcNow, Id = StringExtensions.GetNewToken() },
                new() { OrganizationId = TestConstants.OrganizationId, DefaultProjectId = TestConstants.ProjectIdWithNoRoles, CreatedUtc = utcNow, UpdatedUtc = utcNow, Id = StringExtensions.GetNewToken() },
                new() { DefaultProjectId = TestConstants.ProjectIdWithNoRoles, UserId = TestConstants.UserId, CreatedUtc = utcNow, UpdatedUtc = utcNow, Id = StringExtensions.GetNewToken() }
            }, o => o.ImmediateConsistency());

        Assert.Equal(5, (await _repository.GetByOrganizationIdAsync(TestConstants.OrganizationId)).Total);
        Assert.Equal(2, (await _repository.GetByProjectIdAsync(TestConstants.ProjectId)).Total);
        Assert.Equal(3, (await _repository.GetByProjectIdAsync(TestConstants.ProjectIdWithNoRoles)).Total);

        await _repository.RemoveAllByProjectIdAsync(TestConstants.OrganizationId, TestConstants.ProjectId);
        await RefreshDataAsync();

        Assert.Equal(4, (await _repository.GetByOrganizationIdAsync(TestConstants.OrganizationId)).Total);
        Assert.Equal(1, (await _repository.GetByProjectIdAsync(TestConstants.ProjectId)).Total);
        Assert.Equal(3, (await _repository.GetByProjectIdAsync(TestConstants.ProjectIdWithNoRoles)).Total);

        await _repository.RemoveAllByProjectIdAsync(TestConstants.OrganizationId, TestConstants.ProjectIdWithNoRoles);
        await RefreshDataAsync();

        Assert.Equal(3, (await _repository.GetByOrganizationIdAsync(TestConstants.OrganizationId)).Total);
        Assert.Equal(1, (await _repository.GetByProjectIdAsync(TestConstants.ProjectId)).Total);
        Assert.Equal(2, (await _repository.GetByProjectIdAsync(TestConstants.ProjectIdWithNoRoles)).Total);

        await _repository.RemoveAllByOrganizationIdAsync(TestConstants.OrganizationId);
        await RefreshDataAsync();

        Assert.Equal(0, (await _repository.GetByOrganizationIdAsync(TestConstants.OrganizationId)).Total);
        Assert.Equal(0, (await _repository.GetByProjectIdAsync(TestConstants.ProjectId)).Total);
        Assert.Equal(1, (await _repository.GetByProjectIdAsync(TestConstants.ProjectIdWithNoRoles)).Total);
    }

    [Fact]
    public async Task GetAndRemoveByByUserIdAsync()
    {
        var utcNow = DateTime.UtcNow;
        await _repository.AddAsync(new List<Token> {
                new() { OrganizationId = TestConstants.OrganizationId, CreatedUtc = utcNow, UpdatedUtc = utcNow, Id = StringExtensions.GetNewToken(), Type = TokenType.Access },
                new() { OrganizationId = TestConstants.OrganizationId, UserId = TestConstants.UserId, CreatedUtc = utcNow, UpdatedUtc = utcNow, Id = StringExtensions.GetNewToken(), Type = TokenType.Access },
                new() { OrganizationId = TestConstants.OrganizationId, UserId = TestConstants.UserId, CreatedUtc = utcNow, UpdatedUtc = utcNow, Id = StringExtensions.GetNewToken(), Type = TokenType.Authentication }
            }, o => o.ImmediateConsistency());
        Assert.Equal(1, (await _repository.GetByTypeAndUserIdAsync(TokenType.Access, TestConstants.UserId)).Total);
        Assert.Equal(1, (await _repository.GetByTypeAndUserIdAsync(TokenType.Authentication, TestConstants.UserId)).Total);

        await _repository.RemoveAllByUserIdAsync(TestConstants.UserId, o => o.ImmediateConsistency());
        Assert.Equal(0, (await _repository.GetByTypeAndUserIdAsync(TokenType.Access, TestConstants.UserId)).Total);
        Assert.Equal(0, (await _repository.GetByTypeAndUserIdAsync(TokenType.Authentication, TestConstants.UserId)).Total);
        Assert.Equal(1, (await _repository.GetByOrganizationIdAsync(TestConstants.OrganizationId)).Total);
    }

    [Fact]
    public async Task GetByTypeAndProjectId_FieldOr_MatchesProjectIdOrDefaultProjectId()
    {
        // Arrange
        var utcNow = DateTime.UtcNow;
        await _repository.AddAsync(new List<Token>
        {
            new() { OrganizationId = TestConstants.OrganizationId, ProjectId = TestConstants.ProjectId, Type = TokenType.Access, CreatedUtc = utcNow, UpdatedUtc = utcNow, Id = StringExtensions.GetNewToken() },
            new() { OrganizationId = TestConstants.OrganizationId, DefaultProjectId = TestConstants.ProjectId, Type = TokenType.Access, CreatedUtc = utcNow, UpdatedUtc = utcNow, Id = StringExtensions.GetNewToken() },
            new() { OrganizationId = TestConstants.OrganizationId, ProjectId = TestConstants.ProjectId, Type = TokenType.Authentication, CreatedUtc = utcNow, UpdatedUtc = utcNow, Id = StringExtensions.GetNewToken() },
            new() { OrganizationId = TestConstants.OrganizationId, ProjectId = TestConstants.ProjectIdWithNoRoles, Type = TokenType.Access, CreatedUtc = utcNow, UpdatedUtc = utcNow, Id = StringExtensions.GetNewToken() },
        }, o => o.ImmediateConsistency());

        // Act
        var accessResults = await _repository.GetByTypeAndProjectIdAsync(TokenType.Access, TestConstants.ProjectId, o => o.PageLimit(10));
        var authenticationResults = await _repository.GetByTypeAndProjectIdAsync(TokenType.Authentication, TestConstants.ProjectId, o => o.PageLimit(10));

        // Assert
        Assert.Equal(2, accessResults.Total);
        Assert.Single(authenticationResults.Documents);
    }

    [Fact]
    public async Task GetDefaultClientTokenAsync_SourceMapTokenPrecedesClientToken_ReturnsClientToken()
    {
        var utcNow = DateTime.UtcNow;
        await _repository.AddAsync([
            new Token
            {
                OrganizationId = TestConstants.OrganizationId,
                ProjectId = TestConstants.ProjectId,
                Type = TokenType.Access,
                Scopes = [AuthorizationRoles.SourceMapsWrite],
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow,
                Id = StringExtensions.GetNewToken()
            },
            new Token
            {
                OrganizationId = TestConstants.OrganizationId,
                ProjectId = TestConstants.ProjectId,
                Type = TokenType.Access,
                Scopes = [AuthorizationRoles.Client],
                CreatedUtc = utcNow.AddMinutes(1),
                UpdatedUtc = utcNow.AddMinutes(1),
                Id = StringExtensions.GetNewToken()
            }
        ], options => options.ImmediateConsistency());

        var results = await _repository.GetDefaultClientTokenAsync(TestConstants.ProjectId, options => options.PageLimit(1));

        var token = Assert.Single(results.Documents);
        Assert.Contains(AuthorizationRoles.Client, token.Scopes);
    }

    [Fact]
    public async Task GetDefaultClientTokenAsync_LegacyTokenWithoutScopes_ReturnsLegacyToken()
    {
        var utcNow = DateTime.UtcNow;
        await _repository.AddAsync([
            new Token
            {
                OrganizationId = TestConstants.OrganizationId,
                ProjectId = TestConstants.ProjectId,
                Type = TokenType.Access,
                Scopes = [AuthorizationRoles.SourceMapsWrite],
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow,
                Id = StringExtensions.GetNewToken()
            },
            new Token
            {
                OrganizationId = TestConstants.OrganizationId,
                ProjectId = TestConstants.ProjectId,
                Type = TokenType.Access,
                CreatedUtc = utcNow.AddMinutes(1),
                UpdatedUtc = utcNow.AddMinutes(1),
                Id = StringExtensions.GetNewToken()
            }
        ], options => options.ImmediateConsistency());

        var results = await _repository.GetDefaultClientTokenAsync(TestConstants.ProjectId, options => options.PageLimit(1));

        var token = Assert.Single(results.Documents);
        Assert.Empty(token.Scopes);
    }

    private Task<Token> AddTokenAsync(bool isSuspended = false)
    {
        var token = _tokenData.GenerateToken(generateId: true, organizationId: TestConstants.OrganizationId, projectId: TestConstants.ProjectId);
        token.IsSuspended = isSuspended;
        return _repository.AddAsync(token, o => o.ImmediateConsistency());
    }
}
