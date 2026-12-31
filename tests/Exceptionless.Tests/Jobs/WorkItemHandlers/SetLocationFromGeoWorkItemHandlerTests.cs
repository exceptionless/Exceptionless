using Exceptionless.Core.Geo;
using Exceptionless.Core.Jobs.WorkItemHandlers;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.Core.Repositories;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Lock;
using Foundatio.Repositories;
using Foundatio.Serializer;
using Xunit;

namespace Exceptionless.Tests.Jobs.WorkItemHandlers;

public sealed class SetLocationFromGeoWorkItemHandlerTests : IntegrationTestsBase
{
    private const string Geo = "44.5241,-87.9056";
    private readonly ScopedCacheClient _geoCache;
    private readonly IEventRepository _eventRepository;
    private readonly StubGeocodeService _geocodeService = new();
    private readonly SetLocationFromGeoWorkItemHandler _handler;
    private readonly ITextSerializer _serializer;

    public SetLocationFromGeoWorkItemHandlerTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        var cache = GetService<ICacheClient>();
        _geoCache = new ScopedCacheClient(cache, "Geo");
        var lockProvider = GetService<ILockProvider>();
        _eventRepository = GetService<IEventRepository>();
        _handler = new SetLocationFromGeoWorkItemHandler(cache, _eventRepository, _geocodeService, lockProvider, Log);
        _serializer = GetService<ITextSerializer>();
    }

    [Fact]
    public async Task HandleItemAsync_WithCachedLocation_SavesLocationWithoutLookup()
    {
        // Arrange
        await _geoCache.SetAsync(Geo, new Location { Country = "US", Level1 = "WI", Locality = "Green Bay" });
        var (_, events) = await CreateDataAsync(d => d.Event().TestProject().Geo(Geo));
        var context = await CreateContextAsync(events.Single().Id, Geo);

        // Act
        await _handler.HandleItemAsync(context);

        // Assert
        var ev = await _eventRepository.GetByIdAsync(events.Single().Id);
        Assert.NotNull(ev);
        Assert.Equal("Green Bay", ev.GetLocation(_serializer, _logger)?.Locality);
        Assert.Equal(0, _geocodeService.CallCount);
    }

    [Fact]
    public async Task HandleItemAsync_WithSearchFields_KeepsEventSearchable()
    {
        // Arrange
        const string parentId = "parent-event";
        var (_, events) = await CreateDataAsync(d => d.Event().TestProject().Geo(Geo).Reference("parent", parentId).Mutate(e =>
        {
            e.Data!["plan"] = "enterprise";
            e.Data[Event.KnownDataKeys.Error] = new Error { Type = "System.TimeoutException", Message = "Timed out" };
        }));
        await _geoCache.SetAsync(Geo, new Location { Country = "US", Level1 = "WI", Locality = "Green Bay" });
        var context = await CreateContextAsync(events.Single().Id, Geo);

        // Act
        await _handler.HandleItemAsync(context);
        await RefreshDataAsync();

        // Assert
        var results = await _eventRepository.FindAsync(q => q.FilterExpression($"ref.parent:{parentId} data.plan:enterprise error.type:TimeoutException"));
        var ev = Assert.Single(results.Documents);
        Assert.Equal("Green Bay", ev.GetLocation(_serializer, _logger)?.Locality);

        // The ingest pipeline derives a root level error field that must not end up in the custom data.
        Assert.False(ev.Data!.ContainsKey("error"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("invalid")]
    public async Task HandleItemAsync_WithoutValidGeo_DoesNotLookUpLocation(string? geo)
    {
        // Arrange
        _geocodeService.Result = new GeoResult { Country = "US" };
        var (_, events) = await CreateDataAsync(d => d.Event().TestProject());
        var context = await CreateContextAsync(events.Single().Id, geo);

        // Act
        await _handler.HandleItemAsync(context);

        // Assert
        var ev = await _eventRepository.GetByIdAsync(events.Single().Id);
        Assert.NotNull(ev);
        Assert.Null(ev.GetLocation(_serializer, _logger));
        Assert.Equal(0, _geocodeService.CallCount);
    }

    [Fact]
    public async Task HandleItemAsync_WithoutCachedLocation_SavesAndCachesLookedUpLocation()
    {
        // Arrange
        _geocodeService.Result = new GeoResult { Country = "US", Level1 = "WI", Locality = "Green Bay" };
        var (_, events) = await CreateDataAsync(d => d.Event().TestProject().Geo(Geo));
        var context = await CreateContextAsync(events.Single().Id, Geo);

        // Act
        await _handler.HandleItemAsync(context);

        // Assert
        var ev = await _eventRepository.GetByIdAsync(events.Single().Id);
        Assert.NotNull(ev);
        Assert.Equal("Green Bay", ev.GetLocation(_serializer, _logger)?.Locality);
        Assert.Equal((44.5241, -87.9056), _geocodeService.LastCoordinates);
        var cachedLocation = await _geoCache.GetAsync<Location?>(Geo, null);
        Assert.Equal("Green Bay", cachedLocation?.Locality);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HandleItemAsync_LocationNotFound_LeavesEventAndCacheUnchanged(bool lookupFails)
    {
        // Arrange
        if (lookupFails)
            _geocodeService.Exception = new HttpRequestException("Geocoding is unavailable");
        var (_, events) = await CreateDataAsync(d => d.Event().TestProject().Geo(Geo));
        var context = await CreateContextAsync(events.Single().Id, Geo);

        // Act
        await _handler.HandleItemAsync(context);

        // Assert
        Assert.Equal(1, _geocodeService.CallCount);
        var ev = await _eventRepository.GetByIdAsync(events.Single().Id);
        Assert.NotNull(ev);
        Assert.Null(ev.GetLocation(_serializer, _logger));
        Assert.False(await _geoCache.ExistsAsync(Geo));
    }

    [Fact]
    public async Task HandleItemAsync_EventDeleted_CachesLocationWithoutCreatingEvent()
    {
        // Arrange
        _geocodeService.Result = new GeoResult { Country = "US", Level1 = "WI", Locality = "Green Bay" };
        var (_, events) = await CreateDataAsync(d => d.Event().TestProject().Geo(Geo));
        await _eventRepository.RemoveAsync(events.Single(), o => o.ImmediateConsistency());
        var context = await CreateContextAsync(events.Single().Id, Geo);

        // Act
        await _handler.HandleItemAsync(context);
        await RefreshDataAsync();

        // Assert
        Assert.Equal(0, await _eventRepository.CountAsync());
        Assert.True(await _geoCache.ExistsAsync(Geo));
    }

    private async Task<WorkItemContext> CreateContextAsync(string eventId, string? geo)
    {
        var workItem = new SetLocationFromGeoWorkItem { EventId = eventId, Geo = geo };
        var workItemLock = await _handler.GetWorkItemLockAsync(workItem, TestCancellationToken);
        Assert.NotNull(workItemLock);

        return new WorkItemContext(workItem, "test-job", workItemLock, TestCancellationToken, static (_, _) => Task.CompletedTask);
    }

    private sealed class StubGeocodeService : IGeocodeService
    {
        public int CallCount { get; private set; }
        public Exception? Exception { get; set; }
        public (double Latitude, double Longitude)? LastCoordinates { get; private set; }
        public GeoResult? Result { get; set; }

        public Task<GeoResult?> ReverseGeocodeAsync(double latitude, double longitude, CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastCoordinates = (latitude, longitude);
            return Exception is null ? Task.FromResult(Result) : Task.FromException<GeoResult?>(Exception);
        }
    }
}
