using Exceptionless.Core.Extensions;
using Exceptionless.Core.Geo;
using Exceptionless.Core.Jobs;
using Exceptionless.DateTimeExtensions;
using Foundatio.Caching;
using Foundatio.Storage;
using MaxMind.GeoIP2;
using MaxMind.GeoIP2.Exceptions;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Insulation.Geo;

public class MaxMindGeoIpService : IGeoIpService, IDisposable
{
    private readonly InMemoryCacheClient _localCache;
    private readonly IFileStorage _storage;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private readonly Lock _databaseLock = new();
    private DatabaseReader? _database;
    private DateTime _nextDatabaseCheckUtc = DateTime.MinValue;
    private bool _isDisposed;

    public MaxMindGeoIpService(IFileStorage storage, TimeProvider timeProvider, ILoggerFactory loggerFactory)
    {
        _storage = storage;
        _timeProvider = timeProvider;
        _localCache = new InMemoryCacheClient(new InMemoryCacheClientOptions { MaxItems = 250, CloneValues = true, TimeProvider = timeProvider, LoggerFactory = loggerFactory });
        _logger = loggerFactory.CreateLogger<MaxMindGeoIpService>();
    }

    public async Task<GeoResult?> ResolveIpAsync(string ip, CancellationToken cancellationToken = new())
    {
        if (String.IsNullOrEmpty(ip) || (!ip.Contains('.') && !ip.Contains(':')))
            return null;

        ip = ip.Trim();
        if (ip.IsPrivateNetwork())
            return null;

        var cacheValue = await _localCache.GetAsync<GeoResult?>(ip);
        if (cacheValue.HasValue)
            return cacheValue.Value;

        await EnsureDatabaseAsync(cancellationToken);

        try
        {
            GeoResult? result = null;

            // Disposing the reader frees memory that a running lookup still reads, so a reload can't replace it during a lookup.
            lock (_databaseLock)
            {
                if (_database is null)
                    return null;

                if (_database.TryCity(ip, out var city) && city?.Location is not null)
                {
                    result = new GeoResult
                    {
                        Latitude = city.Location.Latitude,
                        Longitude = city.Location.Longitude,
                        Country = city.Country.IsoCode,
                        Level1 = city.MostSpecificSubdivision.IsoCode,
                        Locality = city.City.Name
                    };
                }
            }

            await _localCache.SetAsync(ip, result);
            return result;
        }
        catch (Exception ex)
        {
            if (ex is GeoIP2Exception)
            {
                _logger.LogTrace(ex, ex.Message);
                await _localCache.SetAsync<GeoResult?>(ip, null);
            }
            else
            {
                _logger.LogError(ex, "Unable to resolve geo location for ip: {IP}", ip);
            }

            return null;
        }
    }

    /// <summary>
    /// Loads the database on the first lookup and again once it is a day old.
    /// </summary>
    private async Task EnsureDatabaseAsync(CancellationToken cancellationToken)
    {
        if (!IsDatabaseCheckDue())
            return;

        // Lookups wait for the first load. During a reload they keep using the current database.
        var timeout = _database is null ? Timeout.InfiniteTimeSpan : TimeSpan.Zero;
        if (!await _loadLock.WaitAsync(timeout, cancellationToken))
            return;

        try
        {
            if (!IsDatabaseCheckDue())
                return;

            var database = await LoadDatabaseAsync(cancellationToken);
            if (database is not null)
                ReplaceDatabase(database);

            // Set this last. Lookups stop waiting for the first load when no check is due.
            var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
            _nextDatabaseCheckUtc = database is null ? utcNow.AddSeconds(30) : utcNow.AddDays(1);
        }
        finally
        {
            _loadLock.Release();
        }
    }

    private bool IsDatabaseCheckDue() => !_timeProvider.GetUtcNow().UtcDateTime.IsBefore(_nextDatabaseCheckUtc);

    private async Task<DatabaseReader?> LoadDatabaseAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!await _storage.ExistsAsync(DownloadGeoIPDatabaseJob.GEO_IP_DATABASE_PATH))
            {
                _logger.LogWarning("No GeoIP database was found");
                return null;
            }

            _logger.LogInformation("Loading GeoIP database");
            using var stream = await _storage.GetFileStreamAsync(DownloadGeoIPDatabaseJob.GEO_IP_DATABASE_PATH, StreamMode.Read, cancellationToken);
            if (stream is null)
            {
                _logger.LogWarning("GeoIP database stream was null");
                return null;
            }

            return new DatabaseReader(stream);
        }
        // A canceled lookup is not a failed load, so the next lookup can load the database right away.
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Unable to open GeoIP database: {Message}", ex.Message);
            return null;
        }
    }

    private void ReplaceDatabase(DatabaseReader? database)
    {
        lock (_databaseLock)
        {
            _database?.Dispose();
            _database = null;

            // The service can be disposed while the database is still loading.
            if (_isDisposed)
                database?.Dispose();
            else
                _database = database;
        }
    }

    public void Dispose()
    {
        lock (_databaseLock)
        {
            _isDisposed = true;
            ReplaceDatabase(null);
        }

        GC.SuppressFinalize(this);
    }
}
