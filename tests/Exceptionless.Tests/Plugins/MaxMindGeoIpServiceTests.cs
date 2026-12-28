using System.Buffers.Binary;
using System.Text;
using Exceptionless.Core.Geo;
using Exceptionless.Core.Jobs;
using Exceptionless.Insulation.Geo;
using Foundatio.Storage;
using Xunit;

namespace Exceptionless.Tests.Plugins;

public sealed class MaxMindGeoIpServiceTests : TestWithServices
{
    private readonly PausableFileStorage _storage = new();
    private readonly MaxMindGeoIpService _service;

    public MaxMindGeoIpServiceTests(ITestOutputHelper output) : base(output)
    {
        _service = new MaxMindGeoIpService(_storage, TimeProvider, Log);
    }

    [Fact]
    public async Task ResolveIpAsync_WhileDatabaseLoads_WaitsForDatabase()
    {
        // Arrange
        await SaveDatabaseAsync("US");
        _storage.PauseReads();

        // Act
        var first = _service.ResolveIpAsync("8.8.8.8", TestCancellationToken);
        await _storage.ReadStarted.WaitAsync(TestCancellationToken);
        var second = _service.ResolveIpAsync("8.8.4.4", TestCancellationToken);
        _storage.ResumeReads();
        GeoResult?[] results = await Task.WhenAll(first, second);

        // Assert
        Assert.All(results, result => Assert.Equal("US", result?.Country));
    }

    [Fact]
    public async Task ResolveIpAsync_WhileDatabaseReloads_UsesCurrentDatabase()
    {
        // Arrange
        await SaveDatabaseAsync("US");
        await _service.ResolveIpAsync("8.8.8.8", TestCancellationToken);
        await SaveDatabaseAsync("CA");
        TimeProvider.Advance(TimeSpan.FromDays(2));
        _storage.PauseReads();

        // Act
        var reloading = _service.ResolveIpAsync("8.8.4.4", TestCancellationToken);
        await _storage.ReadStarted.WaitAsync(TestCancellationToken);
        var duringReload = await _service.ResolveIpAsync("1.1.1.1", TestCancellationToken);
        _storage.ResumeReads();
        var afterReload = await reloading;

        // Assert
        Assert.Equal("US", duringReload?.Country);
        Assert.Equal("CA", afterReload?.Country);
    }

    [Fact]
    public async Task ResolveIpAsync_WhenReloadFindsNoDatabase_KeepsCurrentDatabase()
    {
        // Arrange
        await SaveDatabaseAsync("US");
        await _service.ResolveIpAsync("8.8.8.8", TestCancellationToken);
        await _storage.DeleteFileAsync(DownloadGeoIPDatabaseJob.GEO_IP_DATABASE_PATH, TestCancellationToken);
        TimeProvider.Advance(TimeSpan.FromDays(2));

        // Act
        var result = await _service.ResolveIpAsync("8.8.4.4", TestCancellationToken);

        // Assert
        Assert.Equal("US", result?.Country);
    }

    [Fact]
    public async Task ResolveIpAsync_WhenReloadFindsPartialDatabase_KeepsCurrentDatabase()
    {
        // Arrange
        await SaveDatabaseAsync("US");
        await _service.ResolveIpAsync("8.8.8.8", TestCancellationToken);
        byte[] database = CreateDatabase("CA");
        using var partialDatabase = new MemoryStream(database, 0, database.Length / 2);
        await _storage.SaveFileAsync(DownloadGeoIPDatabaseJob.GEO_IP_DATABASE_PATH, partialDatabase, TestCancellationToken);
        TimeProvider.Advance(TimeSpan.FromDays(2));

        // Act
        var result = await _service.ResolveIpAsync("8.8.4.4", TestCancellationToken);

        // Assert
        Assert.Equal("US", result?.Country);
    }

    [Fact]
    public async Task ResolveIpAsync_LoadingLookupIsCanceled_WaitingLookupLoadsDatabase()
    {
        // Arrange
        await SaveDatabaseAsync("US");
        _storage.PauseReads();
        using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(TestCancellationToken);

        // Act
        var loading = _service.ResolveIpAsync("8.8.8.8", cancellationTokenSource.Token);
        await _storage.ReadStarted.WaitAsync(TestCancellationToken);
        var waiting = _service.ResolveIpAsync("8.8.4.4", TestCancellationToken);
        await cancellationTokenSource.CancelAsync();
        _storage.ResumeReads();
        var result = await waiting;

        // Assert
        Assert.Equal("US", result?.Country);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loading);
    }

    [Fact]
    public async Task ResolveIpAsync_DisposedWhileDatabaseLoads_ReturnsNothing()
    {
        // Arrange
        await SaveDatabaseAsync("US");
        _storage.PauseReads();

        // Act
        var resolving = _service.ResolveIpAsync("8.8.8.8", TestCancellationToken);
        await _storage.ReadStarted.WaitAsync(TestCancellationToken);
        _service.Dispose();
        _storage.ResumeReads();
        var result = await resolving;

        // Assert
        Assert.Null(result);
    }

    public override ValueTask DisposeAsync()
    {
        _service.Dispose();
        _storage.Dispose();
        return base.DisposeAsync();
    }

    private async Task SaveDatabaseAsync(string country)
    {
        using var stream = new MemoryStream(CreateDatabase(country));
        await _storage.SaveFileAsync(DownloadGeoIPDatabaseJob.GEO_IP_DATABASE_PATH, stream, TestCancellationToken);
    }

    /// <summary>
    /// Creates the smallest valid city database (https://maxmind.github.io/MaxMind-DB/): one node that sends every address to the same location.
    /// </summary>
    private static byte[] CreateDatabase(string country)
    {
        const byte nodeCount = 1;
        const byte separatorSize = 16;
        const byte firstRecord = nodeCount + separatorSize;

        byte[] location = [.. Map(2), .. Text("latitude"), .. Number(38.5), .. Text("longitude"), .. Number(-97.5)];
        byte[] data = [.. Map(2), .. Text("country"), .. Map(1), .. Text("iso_code"), .. Text(country), .. Text("location"), .. location];
        byte[] metadata =
        [
            .. Map(9),
            .. Text("binary_format_major_version"), .. UInt16(2),
            .. Text("binary_format_minor_version"), .. UInt16(0),
            .. Text("build_epoch"), .. UInt64(1),
            .. Text("database_type"), .. Text("GeoLite2-City"),
            .. Text("description"), .. Map(0),
            .. Text("ip_version"), .. UInt16(4),
            .. Text("languages"), .. EmptyArray(),
            .. Text("node_count"), .. UInt32(nodeCount),
            .. Text("record_size"), .. UInt16(24)
        ];

        return [0, 0, firstRecord, 0, 0, firstRecord, .. new byte[separatorSize], .. data, 0xAB, 0xCD, 0xEF, .. "MaxMind.com"u8, .. metadata];

        static byte[] Text(string value) => [(byte)(2 << 5 | value.Length), .. Encoding.UTF8.GetBytes(value)];
        static byte[] Map(byte count) => [(byte)(7 << 5 | count)];
        static byte[] EmptyArray() => [0, 4];
        static byte[] UInt16(byte value) => [5 << 5 | 1, value];
        static byte[] UInt32(byte value) => [6 << 5 | 1, value];
        static byte[] UInt64(byte value) => [1, 2, value];
        static byte[] Number(double value)
        {
            byte[] bytes = new byte[9];
            bytes[0] = 3 << 5 | 8;
            BinaryPrimitives.WriteDoubleBigEndian(bytes.AsSpan(1), value);
            return bytes;
        }
    }

    private sealed class PausableFileStorage : InMemoryFileStorage, IFileStorage
    {
        private readonly TaskCompletionSource _readStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _resumed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _isPaused;

        public Task ReadStarted => _readStarted.Task;

        public void PauseReads() => _isPaused = true;

        public void ResumeReads() => _resumed.TrySetResult();

        async Task<Stream?> IFileStorage.GetFileStreamAsync(string path, StreamMode streamMode, CancellationToken cancellationToken)
        {
            if (_isPaused)
            {
                _readStarted.TrySetResult();
                await _resumed.Task.WaitAsync(cancellationToken);
            }

            return await GetFileStreamAsync(path, streamMode, cancellationToken);
        }
    }
}
