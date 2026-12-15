using Exceptionless.Core.Utility;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Utility;

public sealed class ConnectionLeaseStoreTests(ITestOutputHelper output) : TestWithLoggingBase(output)
{
    [Fact]
    public async Task TryAcquireAsync_ConcurrentConnections_AcquiresExactlyTheLimit()
    {
        // Arrange
        var timeProvider = new ProxyTimeProvider();
        var store = new ConnectionLeaseStore(timeProvider);

        // Act
        bool[] acquired = await Task.WhenAll(Enumerable.Range(0, 100)
            .Select(index => store.TryAcquireAsync("user", $"connection-{index}", 10, TimeSpan.FromMinutes(1))));

        // Assert
        Assert.Equal(10, acquired.Count(value => value));
    }

    [Fact]
    public async Task TryAcquireAsync_ExpiredLease_ReclaimsCapacityAfterReplicaLoss()
    {
        // Arrange
        var timeProvider = new ProxyTimeProvider();
        var store = new ConnectionLeaseStore(timeProvider);

        // Act
        bool lostAcquired = await store.TryAcquireAsync("user", "lost-connection", 1, TimeSpan.FromMinutes(1));
        bool blockedAcquired = await store.TryAcquireAsync("user", "blocked-connection", 1, TimeSpan.FromMinutes(1));

        // Assert
        Assert.True(lostAcquired);
        Assert.False(blockedAcquired);

        // Act
        timeProvider.Advance(TimeSpan.FromMinutes(1));

        bool replacementAcquired = await store.TryAcquireAsync("user", "replacement-connection", 1, TimeSpan.FromMinutes(1));
        bool lostRenewed = await store.RenewAsync("user", "lost-connection", TimeSpan.FromMinutes(1));

        // Assert
        Assert.True(replacementAcquired);
        Assert.False(lostRenewed);
    }
}
