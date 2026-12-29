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
    private readonly TestFileStorage _storage = new();
    private readonly MaxMindGeoIpService _service;

    public MaxMindGeoIpServiceTests(ITestOutputHelper output) : base(output)
    {
        _service = new MaxMindGeoIpService(_storage, TimeProvider, Log);
    }

    [Fact]
    public async Task ResolveIpAsync_AddressInDatabase_ReturnsLocation()
    {
        // Arrange
        await SaveDatabaseAsync("US");

        // Act
        var result = await _service.ResolveIpAsync(" 8.8.8.8 ", TestCancellationToken);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(38.5, result.Latitude);
        Assert.Equal(-97.5, result.Longitude);
        Assert.Equal("US", result.Country);
        Assert.Equal("KS", result.Level1);
        Assert.Equal("Wichita", result.Locality);
    }

    [Theory]
    [InlineData("")]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.1")]
    [InlineData("192.168.0.1")]
    public async Task ResolveIpAsync_NoPublicAddress_ReturnsNothingWithoutLoadingDatabase(string ip)
    {
        // Arrange
        await SaveDatabaseAsync("US");

        // Act
        var result = await _service.ResolveIpAsync(ip, TestCancellationToken);

        // Assert
        Assert.Null(result);
        Assert.Equal(0, _storage.ReadCount);
    }

    [Theory]
    [InlineData("200.0.0.1")]
    [InlineData("not.an.address")]
    public async Task ResolveIpAsync_AddressNotInDatabase_ReturnsNothing(string ip)
    {
        // Arrange
        await SaveDatabaseAsync("US");

        // Act
        var result = await _service.ResolveIpAsync(ip, TestCancellationToken);

        // Assert
        Assert.Null(result);
        Assert.Equal(1, _storage.ReadCount);
    }

    [Fact]
    public async Task ResolveIpAsync_DatabaseWithoutCities_ReturnsNothing()
    {
        // Arrange
        await SaveDatabaseAsync("US", "GeoLite2-ASN");

        // Act
        var result = await _service.ResolveIpAsync("8.8.8.8", TestCancellationToken);

        // Assert
        Assert.Null(result);
        Assert.Equal(1, _storage.ReadCount);
    }

    [Fact]
    public async Task ResolveIpAsync_SameAddressAfterDatabaseChanges_ReturnsCachedLocation()
    {
        // Arrange
        await SaveDatabaseAsync("US");
        await _service.ResolveIpAsync("8.8.8.8", TestCancellationToken);
        await SaveDatabaseAsync("CA");
        TimeProvider.Advance(TimeSpan.FromDays(2));

        // Act
        var result = await _service.ResolveIpAsync("8.8.8.8", TestCancellationToken);

        // Assert
        Assert.Equal("US", result?.Country);
        Assert.Equal(1, _storage.ReadCount);
    }

    [Theory]
    [InlineData(23, "US", 1)]
    [InlineData(25, "CA", 2)]
    public async Task ResolveIpAsync_NewAddressAfterDatabaseChanges_ReloadsDatabaseOnceItIsADayOld(int hours, string expectedCountry, int expectedReadCount)
    {
        // Arrange
        await SaveDatabaseAsync("US");
        await _service.ResolveIpAsync("8.8.8.8", TestCancellationToken);
        await SaveDatabaseAsync("CA");
        TimeProvider.Advance(TimeSpan.FromHours(hours));

        // Act
        var result = await _service.ResolveIpAsync("8.8.4.4", TestCancellationToken);

        // Assert
        Assert.Equal(expectedCountry, result?.Country);
        Assert.Equal(expectedReadCount, _storage.ReadCount);
    }

    [Fact]
    public async Task ResolveIpAsync_DatabaseIsIncomplete_ReturnsNothing()
    {
        // Arrange
        await SaveIncompleteDatabaseAsync("US");

        // Act
        var result = await _service.ResolveIpAsync("8.8.8.8", TestCancellationToken);

        // Assert
        Assert.Null(result);
        Assert.Equal(1, _storage.ReadCount);
    }

    [Fact]
    public async Task ResolveIpAsync_DatabaseWasIncomplete_LoadsDatabaseAfterThirtySeconds()
    {
        // Arrange
        await SaveIncompleteDatabaseAsync("US");
        await _service.ResolveIpAsync("8.8.8.8", TestCancellationToken);
        await SaveDatabaseAsync("US");
        TimeProvider.Advance(TimeSpan.FromSeconds(31));

        // Act
        var result = await _service.ResolveIpAsync("8.8.8.8", TestCancellationToken);

        // Assert
        Assert.Equal("US", result?.Country);
    }

    [Fact]
    public async Task ResolveIpAsync_StorageReturnsNoStream_ReturnsNothing()
    {
        // Arrange
        await SaveDatabaseAsync("US");
        _storage.ReturnsNoStream = true;

        // Act
        var result = await _service.ResolveIpAsync("8.8.8.8", TestCancellationToken);

        // Assert
        Assert.Null(result);
        Assert.Equal(1, _storage.ReadCount);
    }

    [Theory]
    [InlineData(29, null)]
    [InlineData(31, "US")]
    public async Task ResolveIpAsync_DatabaseWasMissing_ChecksAgainAfterThirtySeconds(int seconds, string? expectedCountry)
    {
        // Arrange
        await _service.ResolveIpAsync("8.8.8.8", TestCancellationToken);
        await SaveDatabaseAsync("US");
        TimeProvider.Advance(TimeSpan.FromSeconds(seconds));

        // Act
        var result = await _service.ResolveIpAsync("8.8.8.8", TestCancellationToken);

        // Assert
        Assert.Equal(expectedCountry, result?.Country);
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
        await SaveIncompleteDatabaseAsync("CA");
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

    private async Task SaveDatabaseAsync(string country, string databaseType = "GeoLite2-City")
    {
        using var stream = new MemoryStream(CreateDatabase(country, databaseType));
        await _storage.SaveFileAsync(DownloadGeoIPDatabaseJob.GEO_IP_DATABASE_PATH, stream, TestCancellationToken);
    }

    private async Task SaveIncompleteDatabaseAsync(string country)
    {
        byte[] database = CreateDatabase(country);
        using var stream = new MemoryStream(database, 0, database.Length / 2);
        await _storage.SaveFileAsync(DownloadGeoIPDatabaseJob.GEO_IP_DATABASE_PATH, stream, TestCancellationToken);
    }

    /// <summary>
    /// Creates the smallest valid city database (https://maxmind.github.io/MaxMind-DB/): one node that sends every address below 128.0.0.0 to the same location.
    /// </summary>
    private static byte[] CreateDatabase(string country, string databaseType = "GeoLite2-City")
    {
        const byte nodeCount = 1;
        const byte separatorSize = 16;
        const byte firstRecord = nodeCount + separatorSize;

        byte[] location = [.. Map(2), .. Text("latitude"), .. Number(38.5), .. Text("longitude"), .. Number(-97.5)];
        byte[] city = [.. Map(1), .. Text("names"), .. Map(1), .. Text("en"), .. Text("Wichita")];
        byte[] subdivisions = [.. Array(1), .. Map(1), .. Text("iso_code"), .. Text("KS")];
        byte[] data =
        [
            .. Map(4),
            .. Text("city"), .. city,
            .. Text("country"), .. Map(1), .. Text("iso_code"), .. Text(country),
            .. Text("location"), .. location,
            .. Text("subdivisions"), .. subdivisions
        ];
        byte[] metadata =
        [
            .. Map(9),
            .. Text("binary_format_major_version"), .. UInt16(2),
            .. Text("binary_format_minor_version"), .. UInt16(0),
            .. Text("build_epoch"), .. UInt64(1),
            .. Text("database_type"), .. Text(databaseType),
            .. Text("description"), .. Map(0),
            .. Text("ip_version"), .. UInt16(4),
            .. Text("languages"), .. Array(0),
            .. Text("node_count"), .. UInt32(nodeCount),
            .. Text("record_size"), .. UInt16(24)
        ];

        return [0, 0, firstRecord, 0, 0, nodeCount, .. new byte[separatorSize], .. data, 0xAB, 0xCD, 0xEF, .. "MaxMind.com"u8, .. metadata];

        static byte[] Text(string value) => [(byte)(2 << 5 | value.Length), .. Encoding.UTF8.GetBytes(value)];
        static byte[] Map(byte count) => [(byte)(7 << 5 | count)];
        static byte[] Array(byte count) => [count, 4];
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

    private sealed class TestFileStorage : InMemoryFileStorage, IFileStorage
    {
        private readonly TaskCompletionSource _readStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _resumed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _isPaused;

        public int ReadCount { get; private set; }

        public bool ReturnsNoStream { get; set; }

        public Task ReadStarted => _readStarted.Task;

        public void PauseReads() => _isPaused = true;

        public void ResumeReads() => _resumed.TrySetResult();

        async Task<Stream?> IFileStorage.GetFileStreamAsync(string path, StreamMode streamMode, CancellationToken cancellationToken)
        {
            ReadCount++;
            if (_isPaused)
            {
                _readStarted.TrySetResult();
                await _resumed.Task.WaitAsync(cancellationToken);
            }

            return ReturnsNoStream ? null : await GetFileStreamAsync(path, streamMode, cancellationToken);
        }
    }
}
