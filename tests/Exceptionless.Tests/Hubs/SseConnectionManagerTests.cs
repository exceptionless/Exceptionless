using Exceptionless.Core.Utility;
using Exceptionless.Web.Hubs;
using Foundatio.Serializer;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Exceptionless.Tests.Hubs;

public sealed class SseConnectionManagerTests : TestWithServices
{
    private const string OrganizationId = "organization-id";
    private const string UserId = "user-id";
    private readonly ConnectionMapping _connectionMapping = new();
    private readonly SseConnectionManager _connectionManager;
    private readonly ITextSerializer _serializer;
    private readonly FakeTimeProvider _time = new();

    public SseConnectionManagerTests(ITestOutputHelper output) : base(output)
    {
        _serializer = GetService<ITextSerializer>();
        _connectionManager = new SseConnectionManager(_connectionMapping, _serializer, _time);
    }

    [Fact]
    public async Task StreamAsync_ClientDisconnects_EndsNormallyAndUnregisters()
    {
        // Arrange
        using var disconnected = CancellationTokenSource.CreateLinkedTokenSource(TestCancellationToken);
        await using var stream = _connectionManager.StreamAsync(UserId, [OrganizationId], DateTimeOffset.MaxValue, () => Task.FromResult(true), () => { }, disconnected.Token).GetAsyncEnumerator(TestCancellationToken);

        // Act
        await stream.MoveNextAsync();
        int userConnections = (await _connectionMapping.GetUserIdConnectionsAsync(UserId)).Count;
        int organizationConnections = await _connectionMapping.GetGroupConnectionCountAsync(OrganizationId);
        await disconnected.CancelAsync();
        bool hasMore = await stream.MoveNextAsync();

        // Assert
        Assert.Equal(1, userConnections);
        Assert.Equal(1, organizationConnections);
        Assert.False(hasMore);
        Assert.Equal(0, _connectionMapping.TrackedKeyCount);
    }

    [Fact]
    public async Task StreamAsync_CredentialsExpire_KeepsAliveUntilExpiration()
    {
        // Arrange
        var expiresUtc = _time.GetUtcNow() + SseConnectionManager.KeepAliveInterval * 2;
        await using var stream = _connectionManager.StreamAsync(UserId, [OrganizationId], expiresUtc, () => Task.FromResult(true), () => { }, TestCancellationToken).GetAsyncEnumerator(TestCancellationToken);
        await stream.MoveNextAsync();

        // Act
        _time.Advance(SseConnectionManager.KeepAliveInterval);
        bool aliveBeforeExpiration = await stream.MoveNextAsync();
        string keepAlive = stream.Current;
        _time.Advance(SseConnectionManager.KeepAliveInterval);
        bool aliveAfterExpiration = await stream.MoveNextAsync();

        // Assert
        Assert.True(aliveBeforeExpiration);
        Assert.Equal("{}", keepAlive);
        Assert.False(aliveAfterExpiration);
    }

    [Fact]
    public async Task AddOrganizationAsync_StreamEndsBeforeItIsRegistered_LeavesNoRegistration()
    {
        // Arrange
        var connectionMapping = new DelayedConnectionMapping(_connectionMapping);
        using var connectionManager = new SseConnectionManager(connectionMapping, _serializer, _time);
        await using var stream = connectionManager.StreamAsync(UserId, [], DateTimeOffset.MaxValue, () => Task.FromResult(true), () => { }, TestCancellationToken).GetAsyncEnumerator(TestCancellationToken);
        await stream.MoveNextAsync();
        string connectionId = Assert.Single(await _connectionMapping.GetUserIdConnectionsAsync(UserId));
        var canAdd = new TaskCompletionSource();
        connectionMapping.CanAdd = canAdd.Task;

        // Act
        var joined = connectionManager.AddOrganizationAsync(connectionId, OrganizationId);
        connectionManager.Close(connectionId);
        bool hasMore = await stream.MoveNextAsync();
        canAdd.SetResult();
        bool isOwner = await joined;

        // Assert
        Assert.True(isOwner);
        Assert.False(hasMore);
        Assert.Equal(0, _connectionMapping.TrackedKeyCount);
    }

    [Fact]
    public async Task Close_ClientStopsReading_AbortsOnlyThatStream()
    {
        // Arrange
        int stalledAborts = 0;
        int healthyAborts = 0;
        await using var stalled = _connectionManager.StreamAsync(UserId, [OrganizationId], DateTimeOffset.MaxValue, () => Task.FromResult(true), () => stalledAborts++, TestCancellationToken).GetAsyncEnumerator(TestCancellationToken);
        await using var healthy = _connectionManager.StreamAsync(UserId, [OrganizationId], DateTimeOffset.MaxValue, () => Task.FromResult(true), () => healthyAborts++, TestCancellationToken).GetAsyncEnumerator(TestCancellationToken);
        await stalled.MoveNextAsync();
        await healthy.MoveNextAsync();

        // Act
        foreach (string connectionId in await _connectionMapping.GetUserIdConnectionsAsync(UserId))
            _connectionManager.Close(connectionId);

        bool healthyHasMore = await healthy.MoveNextAsync();
        _time.Advance(SseConnectionManager.CloseTimeout);

        // Assert
        Assert.False(healthyHasMore);
        Assert.Equal(1, stalledAborts);
        Assert.Equal(0, healthyAborts);
    }

    [Fact]
    public async Task Send_ClientStopsReading_AbortsAndEndsOnlyThatStream()
    {
        // Arrange
        int stalledAborts = 0;
        int healthyAborts = 0;
        await using var stalled = _connectionManager.StreamAsync(UserId, [OrganizationId], DateTimeOffset.MaxValue, () => Task.FromResult(true), () => stalledAborts++, TestCancellationToken).GetAsyncEnumerator(TestCancellationToken);
        await using var healthy = _connectionManager.StreamAsync(UserId, [OrganizationId], DateTimeOffset.MaxValue, () => Task.FromResult(true), () => healthyAborts++, TestCancellationToken).GetAsyncEnumerator(TestCancellationToken);
        await stalled.MoveNextAsync();
        await healthy.MoveNextAsync();
        var connectionIds = await _connectionMapping.GetGroupConnectionsAsync(OrganizationId);

        // Act
        for (int index = 0; index <= SseConnectionManager.MaxPendingMessages + 1; index++)
        {
            _connectionManager.Send(connectionIds, new { index });
            await healthy.MoveNextAsync();
        }

        int drained = 0;
        while (await stalled.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), TestCancellationToken))
            drained++;

        // Assert
        Assert.Equal(SseConnectionManager.MaxPendingMessages, drained);
        Assert.Equal(1, stalledAborts);
        Assert.Equal(0, healthyAborts);
    }
}
