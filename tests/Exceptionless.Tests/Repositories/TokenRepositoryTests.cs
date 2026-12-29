using Exceptionless.Core.Authorization;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Repositories;
using Foundatio.Repositories.Models;
using Xunit;
using Token = Exceptionless.Core.Models.Token;

namespace Exceptionless.Tests.Repositories;

public sealed class TokenRepositoryTests : IntegrationTestsBase
{
    private readonly ITokenRepository _repository;

    public TokenRepositoryTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _repository = GetService<ITokenRepository>();
    }

    [Fact]
    public async Task GetCachedAsync_UnknownToken_LoadsOnce()
    {
        // Arrange
        string id = StringExtensions.GetNewToken();
        var cacheClient = GetService<ICacheClient>();
        var cache = Assert.IsType<InMemoryCacheClient>(cacheClient);

        // Act
        var token = await _repository.GetCachedAsync(id);
        long writes = cache.Writes;
        var cachedToken = await _repository.GetCachedAsync(id);
        long writesWhenCached = cache.Writes - writes;

        // Assert
        Assert.Null(token);
        Assert.Null(cachedToken);
        Assert.Equal(0, writesWhenCached);
    }

    [Fact]
    public async Task GetCachedAsync_CacheEntryHoldsOtherToken_ReturnsNull()
    {
        // Arrange
        var otherToken = await AddTokenAsync();
        string id = StringExtensions.GetNewToken();
        var cacheClient = GetService<ICacheClient>();
        await cacheClient.SetAsync<ICollection<FindHit<Token>>>($"{nameof(Token)}:{id}", [new FindHit<Token>(otherToken.Id, otherToken, 0)]);

        // Act
        var token = await _repository.GetCachedAsync(id);

        // Assert
        Assert.Null(token);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetCachedAsync_CachedTokenIsRemoved_ReturnsNull(bool removeProjectTokens)
    {
        // Arrange
        var token = await AddTokenAsync();
        await _repository.GetCachedAsync(token.Id);
        var cachedToken = await _repository.GetCachedAsync(token.Id);

        // Act
        if (removeProjectTokens)
            await _repository.RemoveAllByProjectIdAsync(token.OrganizationId, token.ProjectId);
        else
            await _repository.RemoveAsync(token.Id);
        var removedToken = await _repository.GetCachedAsync(token.Id);

        // Assert
        Assert.NotNull(cachedToken);
        Assert.Null(removedToken);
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

    private Task<Token> AddTokenAsync()
    {
        var utcNow = DateTime.UtcNow;
        return _repository.AddAsync(new Token
        {
            Id = StringExtensions.GetNewToken(),
            OrganizationId = TestConstants.OrganizationId,
            ProjectId = TestConstants.ProjectId,
            Type = TokenType.Access,
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        }, o => o.ImmediateConsistency());
    }
}
