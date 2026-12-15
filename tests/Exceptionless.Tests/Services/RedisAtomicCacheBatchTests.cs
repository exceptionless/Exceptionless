using Aspire.Hosting;
using Aspire.Hosting.Testing;
using Exceptionless.Core.Configuration;
using Exceptionless.Core.Services;
using Exceptionless.Insulation.Redis;
using Foundatio.Xunit;
using StackExchange.Redis;
using Xunit;

namespace Exceptionless.Tests.Services;

public sealed class RedisAtomicCacheBatchTests : TestWithLoggingBase, IClassFixture<RedisAtomicCacheBatchFixture>
{
    private readonly string _scope = $"atomic-batch-{Guid.NewGuid():N}";
    private readonly IConnectionMultiplexer _connection;
    private readonly RedisAtomicCacheBatch _batch;

    public RedisAtomicCacheBatchTests(ITestOutputHelper output, RedisAtomicCacheBatchFixture fixture) : base(output)
    {
        _connection = fixture.Connection;
        _batch = new RedisAtomicCacheBatch(_connection, new CacheOptions { Scope = _scope }, TimeProvider.System);
    }

    public override async ValueTask DisposeAsync()
    {
        await _connection.GetDatabase().KeyDeleteAsync([
            Key("record"),
            Key("bucket"),
            Key("members"),
            Key("mismatch"),
            Key("mismatch-members"),
            Key("concurrent"),
            Key("wrong-type-scalar"),
            Key("wrong-type-list")
        ]);
        await base.DisposeAsync();
    }

    [Fact]
    public async Task TrySetAllAsync_ExpectedValuesMatch_UpdatesAllValuesWithIndependentExpirations()
    {
        var database = _connection.GetDatabase();
        await database.StringSetAsync(Key("record"), "__EX_MISSING__");
        await database.StringSetAsync(Key("bucket"), "1");
        var expected = new Dictionary<string, string?>
        {
            ["record"] = "__EX_MISSING__",
            ["bucket"] = "1"
        };
        var updates = new Dictionary<string, AtomicCacheValue>
        {
            ["record"] = new("active", TimeSpan.FromHours(1)),
            ["bucket"] = new("2", TimeSpan.FromMinutes(5))
        };

        bool updated = await _batch.TrySetAllAsync(
            expected,
            updates,
            new Dictionary<string, string> { ["members"] = "organization-id" },
            TimeSpan.FromMinutes(5));

        Assert.True(updated);
        Assert.Equal("active", await database.StringGetAsync(Key("record")));
        Assert.Equal("2", await database.StringGetAsync(Key("bucket")));
        Assert.NotNull(await database.SortedSetScoreAsync(Key("members"), "organization-id"));
        Assert.InRange((await database.KeyTimeToLiveAsync(Key("record")))!.Value.TotalMinutes, 59, 60);
        Assert.InRange((await database.KeyTimeToLiveAsync(Key("bucket")))!.Value.TotalMinutes, 4, 5);
    }

    [Fact]
    public async Task TrySetAllAsync_ExpectedValueDoesNotMatch_ChangesNothing()
    {
        var database = _connection.GetDatabase();
        await database.StringSetAsync(Key("mismatch"), "before");

        bool updated = await _batch.TrySetAllAsync(
            new Dictionary<string, string?> { ["mismatch"] = "different" },
            new Dictionary<string, AtomicCacheValue> { ["mismatch"] = new("after", TimeSpan.FromMinutes(5)) },
            new Dictionary<string, string> { ["mismatch-members"] = "member" },
            TimeSpan.FromMinutes(5));

        Assert.False(updated);
        Assert.Equal("before", await database.StringGetAsync(Key("mismatch")));
        Assert.Null(await database.SortedSetScoreAsync(Key("mismatch-members"), "member"));
    }

    [Fact]
    public async Task TrySetAllAsync_ConcurrentWriters_OnlyOneWins()
    {
        var database = _connection.GetDatabase();
        await database.StringSetAsync(Key("concurrent"), "before");
        var expected = new Dictionary<string, string?> { ["concurrent"] = "before" };

        var results = await Task.WhenAll(
            _batch.TrySetAllAsync(expected, new Dictionary<string, AtomicCacheValue> { ["concurrent"] = new("first", TimeSpan.FromMinutes(5)) }),
            _batch.TrySetAllAsync(expected, new Dictionary<string, AtomicCacheValue> { ["concurrent"] = new("second", TimeSpan.FromMinutes(5)) }));

        Assert.Single(results, result => result);
        Assert.Contains((string?)await database.StringGetAsync(Key("concurrent")), new[] { "first", "second" });
    }

    [Fact]
    public async Task TrySetAllAsync_ListKeyHasWrongType_DoesNotChangeScalars()
    {
        var database = _connection.GetDatabase();
        await database.StringSetAsync(Key("wrong-type-scalar"), "before");
        await database.StringSetAsync(Key("wrong-type-list"), "not-a-sorted-set");

        await Assert.ThrowsAsync<RedisServerException>(() => _batch.TrySetAllAsync(
            new Dictionary<string, string?> { ["wrong-type-scalar"] = "before" },
            new Dictionary<string, AtomicCacheValue> { ["wrong-type-scalar"] = new("after", TimeSpan.FromMinutes(5)) },
            new Dictionary<string, string> { ["wrong-type-list"] = "member" },
            TimeSpan.FromMinutes(5)));

        Assert.Equal("before", await database.StringGetAsync(Key("wrong-type-scalar")));
    }

    [Fact]
    public async Task TrySetAllAsync_InvalidBatch_RejectsBeforeRedisMutation()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _batch.TrySetAllAsync(
            new Dictionary<string, string?> { ["expected"] = null },
            new Dictionary<string, AtomicCacheValue> { ["different"] = new("value", TimeSpan.FromMinutes(5)) }));

        await Assert.ThrowsAsync<ArgumentException>(() => _batch.TrySetAllAsync(
            new Dictionary<string, string?> { ["overlap"] = null },
            new Dictionary<string, AtomicCacheValue> { ["overlap"] = new("value", TimeSpan.FromMinutes(5)) },
            new Dictionary<string, string> { ["overlap"] = "member" },
            TimeSpan.FromMinutes(5)));
    }

    private RedisKey Key(string key) => $"{_scope}:{key}";
}

public sealed class RedisAtomicCacheBatchFixture : IAsyncLifetime
{
    private DistributedApplication? _app;

    public IConnectionMultiplexer Connection { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        startup.CancelAfter(TimeSpan.FromMinutes(3));
        var appHost = await DistributedApplicationTestingBuilder.CreateAsync<Projects.Exceptionless_AppHost>(
            ["--test-redis", "--Logging:LogLevel:Default=Warning"], startup.Token);
        _app = await appHost.BuildAsync(startup.Token);
        await _app.StartAsync(startup.Token);
        await _app.ResourceNotifications.WaitForResourceHealthyAsync("Redis", startup.Token);
        string connectionString = await _app.GetConnectionStringAsync("Redis", startup.Token)
            ?? throw new InvalidOperationException("Unable to resolve the Redis connection string.");
        Connection = await ConnectionMultiplexer.ConnectAsync(connectionString);
    }

    public async ValueTask DisposeAsync()
    {
        Connection?.Dispose();
        if (_app is not null)
            await _app.DisposeAsync();
    }
}
