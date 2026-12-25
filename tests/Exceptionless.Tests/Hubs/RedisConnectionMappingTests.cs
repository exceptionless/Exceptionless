using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using Exceptionless.Core.Utility;
using Exceptionless.Insulation.Redis;
using Foundatio.Xunit;
using Microsoft.Extensions.Time.Testing;
using StackExchange.Redis;
using Xunit;

namespace Exceptionless.Tests.Hubs;

public sealed class RedisConnectionMappingTests : TestWithLoggingBase, IClassFixture<RedisConnectionMappingTests.RedisFixture>
{
    private const string OrganizationId = "organization-id";
    private const string UserId = "user-id";
    private readonly RedisFixture _redis;
    private readonly FakeTimeProvider _time = new();

    public RedisConnectionMappingTests(RedisFixture redis, ITestOutputHelper output) : base(output)
    {
        _redis = redis;
    }

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        await _redis.Database.ExecuteAsync("FLUSHDB");
    }

    [Fact]
    public async Task HeartbeatAsync_ServerKilled_RemovesOnlyItsRegistrations()
    {
        // Arrange
        var killedServer = CreateServer(_time);
        await killedServer.GroupAddAsync(OrganizationId, "killed");
        await killedServer.UserIdAddAsync(UserId, "killed");
        killedServer.Dispose();

        _time.Advance(RedisConnectionMapping.DeadServerAge);
        using var runningServer = CreateServer(_time);
        await runningServer.GroupAddAsync(OrganizationId, "running");
        await runningServer.UserIdAddAsync(UserId, "running");

        // A server on the previous version only adds to the set.
        await _redis.Database.SetAddAsync($"Hub:g-{OrganizationId}", "previous-version");

        // Act
        _time.Advance(RedisConnectionMapping.HeartbeatInterval);

        // Assert
        await WaitForServerCountAsync(1);
        Assert.Equal(["previous-version", "running"], (await runningServer.GetGroupConnectionsAsync(OrganizationId)).Order());
        Assert.Equal(["running"], await runningServer.GetUserIdConnectionsAsync(UserId));
        Assert.Equal(1, await CountServerRecordsAsync());
    }

    [Fact]
    public async Task HeartbeatAsync_OtherServerIsLateWithSlowClock_KeepsItsRegistrations()
    {
        // Arrange
        using var slowServer = CreateServer(new FakeTimeProvider(_time.GetUtcNow()));
        await slowServer.GroupAddAsync(OrganizationId, "slow");
        var twelveHoursAheadAndElevenLater = new FakeTimeProvider(_time.GetUtcNow().AddHours(12 + 11));
        using var otherServer = CreateServer(twelveHoursAheadAndElevenLater);

        // Act
        await otherServer.HeartbeatAsync();

        // Assert
        Assert.Equal(["slow"], await otherServer.GetGroupConnectionsAsync(OrganizationId));
    }

    [Fact]
    public async Task HeartbeatAsync_RunningServerWasRemoved_LogsWarning()
    {
        // Arrange
        using var server = CreateServer(_time);
        await RegisterAndRemoveServerAsync(server);
        int warningsBefore = CountWarnings();

        // Act
        await server.HeartbeatAsync();
        await server.HeartbeatAsync();

        // Assert
        Assert.Equal(0, warningsBefore);
        Assert.Equal(1, CountWarnings());
    }

    [Fact]
    public async Task AddAsync_RunningServerWasRemoved_LogsWarning()
    {
        // Arrange
        using var server = CreateServer(_time);
        await RegisterAndRemoveServerAsync(server);
        int warningsBefore = CountWarnings();

        // Act
        await server.UserIdAddAsync(UserId, "new");

        // Assert
        Assert.Equal(0, warningsBefore);
        Assert.Equal(1, CountWarnings());
    }

    [Fact]
    public async Task RemoveAsync_ConnectionClosed_RemovesRegistrationAndServerRecord()
    {
        // Arrange
        using var server = CreateServer(_time);
        await server.GroupAddAsync(OrganizationId, "closed");
        int recordsWhileConnected = await CountServerRecordsAsync();

        // Act
        await server.GroupRemoveAsync(OrganizationId, "closed");

        // Assert
        Assert.Equal(1, recordsWhileConnected);
        Assert.Equal(0, await CountServerRecordsAsync());
        Assert.Empty(await server.GetGroupConnectionsAsync(OrganizationId));
    }

    private RedisConnectionMapping CreateServer(TimeProvider timeProvider)
    {
        return new RedisConnectionMapping(_redis.Connection, timeProvider, Log.CreateLogger<RedisConnectionMapping>());
    }

    private async Task RegisterAndRemoveServerAsync(RedisConnectionMapping server)
    {
        await server.GroupAddAsync(OrganizationId, "open");
        await server.HeartbeatAsync();
        using var otherServer = CreateServer(new FakeTimeProvider(_time.GetUtcNow() + RedisConnectionMapping.DeadServerAge));
        await otherServer.HeartbeatAsync();
    }

    private int CountWarnings()
    {
        return Log.LogEntries.Count(entry => entry.CategoryName == typeof(RedisConnectionMapping).FullName && entry.LogLevel is LogLevel.Warning);
    }

    private async Task<int> CountServerRecordsAsync()
    {
        var keys = (RedisResult[]?)await _redis.Database.ExecuteAsync("KEYS", "Hub:server:*");
        return keys?.Length ?? 0;
    }

    private async Task WaitForServerCountAsync(int count)
    {
        // The timer starts the cleanup in the background, and forgetting the server is its last step.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestCancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        while (await _redis.Database.SortedSetLengthAsync("Hub:servers") != count)
            await Task.Delay(10, timeout.Token);
    }

    /// <summary>
    /// Runs a Redis container only while these tests run, because the shared test services do not include one.
    /// </summary>
    public sealed class RedisFixture : IAsyncLifetime
    {
        private DistributedApplication? _app;
        private ConnectionMultiplexer? _connection;

        public IConnectionMultiplexer Connection => _connection ?? throw new InvalidOperationException("Redis has not started");
        public IDatabase Database => Connection.GetDatabase();

        public async ValueTask InitializeAsync()
        {
            var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.Exceptionless_AppHost>(["--test-services"], TestContext.Current.CancellationToken);
            // Only Redis is needed. Clearing also leaves the shared Elasticsearch container alone.
            builder.Resources.Clear();
            var endpoint = builder.AddContainer("Redis", "redis", "8.6").WithEndpoint(targetPort: 6379, name: "tcp").GetEndpoint("tcp");
            _app = await builder.BuildAsync(TestContext.Current.CancellationToken);
            await _app.StartAsync(TestContext.Current.CancellationToken);
            await _app.ResourceNotifications.WaitForResourceAsync("Redis", KnownResourceStates.Running, TestContext.Current.CancellationToken);
            _connection = await ConnectionMultiplexer.ConnectAsync($"{endpoint.Host}:{endpoint.Port},connectRetry=10,allowAdmin=true");
        }

        public async ValueTask DisposeAsync()
        {
            if (_connection is not null)
                await _connection.DisposeAsync();

            if (_app is not null)
                await _app.DisposeAsync();
        }
    }
}
