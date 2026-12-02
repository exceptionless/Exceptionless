using Exceptionless.Core;
using Exceptionless.Insulation.Redis;
using StackExchange.Redis;
using Xunit;

namespace Exceptionless.Tests.Utility;

public sealed class RedisConnectionLeaseStoreTests : IClassFixture<RedisTestFixture>
{
    private readonly RedisTestFixture _factory;

    public RedisConnectionLeaseStoreTests(RedisTestFixture factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task TryAcquireAsync_TwoProvidersShareAtomicLimitAndRecoverExpiredLeases()
    {
        // Arrange
        await using var multiplexer = await ConnectionMultiplexer.ConnectAsync(_factory.ConnectionString);
        string scope = $"lease-test-{Guid.NewGuid():N}";
        var first = new RedisConnectionLeaseStore(multiplexer, new AppOptions { AppScope = scope });
        var second = new RedisConnectionLeaseStore(multiplexer, new AppOptions { AppScope = scope });
        string[] connectionIds = Enumerable.Range(0, 40).Select(index => $"connection-{index}").ToArray();

        // Act
        bool[] acquired = await Task.WhenAll(connectionIds.Select((connectionId, index) =>
            (index % 2 is 0 ? first : second).TryAcquireAsync("user", connectionId, 10, TimeSpan.FromMilliseconds(500))));

        // Assert
        Assert.Equal(10, acquired.Count(value => value));

        // Act
        await Task.Delay(TimeSpan.FromMilliseconds(750), TestContext.Current.CancellationToken);
        bool replacementAcquired = await second.TryAcquireAsync("user", "replacement", 10, TimeSpan.FromSeconds(5));
        bool expiredRenewed = await first.RenewAsync("user", connectionIds[Array.FindIndex(acquired, value => value)], TimeSpan.FromSeconds(5));

        // Assert
        Assert.True(replacementAcquired);
        Assert.False(expiredRenewed);
        await second.ReleaseAsync("user", "replacement");
    }
}
