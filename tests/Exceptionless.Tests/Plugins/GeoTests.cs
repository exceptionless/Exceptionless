using System.Diagnostics;
using Exceptionless.Core;
using Exceptionless.Core.Billing;
using Exceptionless.Core.Geo;
using Exceptionless.Core.Jobs;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Plugins.EventProcessor.Default;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Utility;
using Exceptionless.Insulation.Geo;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Resilience;
using Foundatio.Serializer;
using Foundatio.Storage;
using Moq;
using Xunit;

namespace Exceptionless.Tests.Plugins;

public sealed class GeoTests : TestWithServices
{
    private const string GREEN_BAY_COORDINATES = "44.5458,-88.1019";
    private const string GREEN_BAY_IP = "24.208.86.80";
    private const string IRVING_COORDINATES = "32.8489,-96.9667";
    private const string IRVING_IP = "192.91.253.248";
    private readonly BillingManager _billingManager;
    private readonly BillingPlans _plans;
    private readonly AppOptions _options;
    private readonly OrganizationData _organizationData;
    private readonly ProjectData _projectData;
    private readonly ITextSerializer _serializer;

    public GeoTests(ITestOutputHelper output) : base(output)
    {
        _billingManager = GetService<BillingManager>();
        _plans = GetService<BillingPlans>();
        _options = GetService<AppOptions>();
        _organizationData = GetService<OrganizationData>();
        _projectData = GetService<ProjectData>();
        _serializer = GetService<ITextSerializer>();
    }

    private async Task<IGeoIpService> GetResolverAsync(ILoggerFactory loggerFactory)
    {
        if (String.IsNullOrEmpty(_options.MaxMindGeoIpKey))
        {
            _logger.LogInformation("Configure {SettingKey} to run geo tests", nameof(AppOptions.MaxMindGeoIpKey));
            return new NullGeoIpService();
        }

        string dataDirectory = PathHelper.ExpandPath(".\\");
        var storage = new FolderFileStorage(new FolderFileStorageOptions
        {
            Folder = dataDirectory,
            LoggerFactory = loggerFactory
        });

        if (!await storage.ExistsAsync(DownloadGeoIPDatabaseJob.GEO_IP_DATABASE_PATH))
        {
            var job = new DownloadGeoIPDatabaseJob(_options, GetService<ICacheClient>(), storage, TimeProvider, GetService<IResiliencePolicyProvider>(), loggerFactory);
            var result = await job.RunAsync();
            Assert.NotNull(result);
            Assert.True(result.IsSuccess);
        }

        return new MaxMindGeoIpService(storage, TimeProvider, loggerFactory);
    }

    [Fact]
    public async Task WillNotSetLocation()
    {
        var resolver = await GetResolverAsync(Log);
        if (resolver is NullGeoIpService)
            return;

        var plugin = new GeoPlugin(resolver, _serializer, _options, Log);
        var ev = new PersistentEvent { Geo = GREEN_BAY_COORDINATES };
        await plugin.EventBatchProcessingAsync(new List<EventContext> { new(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject()) });

        Assert.Equal(GREEN_BAY_COORDINATES, ev.Geo);
        Assert.Null(ev.GetLocation(_serializer, _logger));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Invalid")]
    [InlineData("x,y")]
    [InlineData("190,180")]
    public async Task WillResetLocation(string? geo)
    {
        var resolver = await GetResolverAsync(Log);
        if (resolver is NullGeoIpService)
            return;

        var plugin = new GeoPlugin(resolver, _serializer, _options, Log);
        var ev = new PersistentEvent { Geo = geo };
        await plugin.EventBatchProcessingAsync(new List<EventContext> { new(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject()) });

        Assert.Null(ev.Geo);
        Assert.Null(ev.GetLocation(_serializer, _logger));
    }

    [Fact]
    public async Task WillSetLocationFromGeo()
    {
        var resolver = await GetResolverAsync(Log);
        if (resolver is NullGeoIpService)
            return;

        var plugin = new GeoPlugin(resolver, _serializer, _options, Log);
        var ev = new PersistentEvent { Geo = GREEN_BAY_IP };
        await plugin.EventBatchProcessingAsync(new List<EventContext> { new(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject()) });

        Assert.NotNull(ev.Geo);
        Assert.NotEqual(GREEN_BAY_IP, ev.Geo);

        var location = ev.GetLocation(_serializer, _logger);
        Assert.Equal("US", location?.Country);
        Assert.Equal("WI", location?.Level1);
        Assert.Equal("Green Bay", location?.Locality);
    }

    [Fact]
    public async Task WillSetLocationFromRequestInfo()
    {
        var resolver = await GetResolverAsync(Log);
        if (resolver is NullGeoIpService)
            return;

        var plugin = new GeoPlugin(resolver, _serializer, _options, Log);
        var ev = new PersistentEvent();
        ev.AddRequestInfo(new RequestInfo { ClientIpAddress = GREEN_BAY_IP });
        await plugin.EventBatchProcessingAsync(new List<EventContext> { new(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject()) });

        Assert.NotNull(ev.Geo);

        var location = ev.GetLocation(_serializer, _logger);
        Assert.Equal("US", location?.Country);
        Assert.Equal("WI", location?.Level1);
        Assert.Equal("Green Bay", location?.Locality);
    }

    [Fact]
    public async Task WillSetLocationFromEnvironmentInfoInfo()
    {
        var resolver = await GetResolverAsync(Log);
        if (resolver is NullGeoIpService)
            return;

        var plugin = new GeoPlugin(resolver, _serializer, _options, Log);
        var ev = new PersistentEvent();
        ev.SetEnvironmentInfo(new EnvironmentInfo { IpAddress = $"127.0.0.1,{GREEN_BAY_IP}" });
        await plugin.EventBatchProcessingAsync(new List<EventContext> { new(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject()) });

        Assert.NotNull(ev.Geo);

        var location = ev.GetLocation(_serializer, _logger);
        Assert.Equal("US", location?.Country);
        Assert.Equal("WI", location?.Level1);
        Assert.Equal("Green Bay", location?.Locality);
    }

    [Fact]
    public async Task WillSetFromSingleGeo()
    {
        var resolver = await GetResolverAsync(Log);
        if (resolver is NullGeoIpService)
            return;

        var plugin = new GeoPlugin(resolver, _serializer, _options, Log);

        var contexts = new List<EventContext> {
                new(new PersistentEvent { Geo = GREEN_BAY_IP }, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject()),
                new(new PersistentEvent { Geo = GREEN_BAY_IP }, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject())
            };

        await plugin.EventBatchProcessingAsync(contexts);

        foreach (var context in contexts)
        {
            AssertCoordinatesAreEqual(GREEN_BAY_COORDINATES, context.Event.Geo);

            var location = context.Event.GetLocation(_serializer, _logger);
            Assert.Equal("US", location?.Country);
            Assert.Equal("WI", location?.Level1);
            Assert.Equal("Green Bay", location?.Locality);
        }
    }

    [Fact]
    public async Task WillNotSetFromMultipleGeo()
    {
        var resolver = await GetResolverAsync(Log);
        if (resolver is NullGeoIpService)
            return;

        var plugin = new GeoPlugin(resolver, _serializer, _options, Log);

        var ev = new PersistentEvent();
        var greenBayEvent = new PersistentEvent { Geo = GREEN_BAY_IP };
        var irvingEvent = new PersistentEvent { Geo = IRVING_IP };
        await plugin.EventBatchProcessingAsync(new List<EventContext> {
                new(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject()),
                new(greenBayEvent, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject()),
                new(irvingEvent, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject())
            });

        AssertCoordinatesAreEqual(GREEN_BAY_COORDINATES, greenBayEvent.Geo);
        var location = greenBayEvent.GetLocation(_serializer, _logger);
        Assert.Equal("US", location?.Country);
        Assert.Equal("WI", location?.Level1);
        Assert.Equal("Green Bay", location?.Locality);

        AssertCoordinatesAreEqual(IRVING_COORDINATES, irvingEvent.Geo);
        location = irvingEvent.GetLocation(_serializer, _logger);
        Assert.Equal("US", location?.Country);
        Assert.Equal("TX", location?.Level1);
        Assert.Equal("Irving", location?.Locality);
    }

    [Fact]
    public async Task EventBatchProcessingAsync_PostsFromDifferentClients_UsesIpAddressOfEachPost()
    {
        // Arrange
        var resolver = new Mock<IGeoIpService>();
        resolver.Setup(r => r.ResolveIpAsync(GREEN_BAY_IP, It.IsAny<CancellationToken>())).ReturnsAsync(new GeoResult { Latitude = 44.5, Longitude = -88.1, Locality = "Green Bay" });
        resolver.Setup(r => r.ResolveIpAsync(IRVING_IP, It.IsAny<CancellationToken>())).ReturnsAsync(new GeoResult { Latitude = 32.8, Longitude = -96.9, Locality = "Irving" });
        var plugin = new GeoPlugin(resolver.Object, _serializer, _options, Log);
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var contexts = new[] { GREEN_BAY_IP, IRVING_IP }
            .Select(ip => new EventContext(new PersistentEvent { Geo = "unknown" }, organization, project, new EventPostInfo { IpAddress = ip }))
            .ToList();

        // Act
        await plugin.EventBatchProcessingAsync(contexts);

        // Assert
        Assert.Equal(["Green Bay", "Irving"], contexts.Select(c => c.Event.GetLocation(_serializer, _logger)?.Locality));
    }

    [Fact]
    public async Task EventBatchProcessingAsync_EqualPostsWithDifferentUsers_UsesIpAddressOfEachUser()
    {
        // Arrange
        var resolver = new Mock<IGeoIpService>();
        resolver.Setup(r => r.ResolveIpAsync(GREEN_BAY_IP, It.IsAny<CancellationToken>())).ReturnsAsync(new GeoResult { Latitude = 44.5, Longitude = -88.1, Locality = "Green Bay" });
        resolver.Setup(r => r.ResolveIpAsync(IRVING_IP, It.IsAny<CancellationToken>())).ReturnsAsync(new GeoResult { Latitude = 32.8, Longitude = -96.9, Locality = "Irving" });
        var plugin = new GeoPlugin(resolver.Object, _serializer, _options, Log);
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var contexts = new[] { GREEN_BAY_IP, IRVING_IP }.Select(ip =>
        {
            var ev = new PersistentEvent { Geo = "unknown" };
            ev.AddRequestInfo(new RequestInfo { ClientIpAddress = ip });
            return new EventContext(ev, organization, project, new EventPostInfo { IpAddress = "10.0.0.1" });
        }).ToList();

        // Act
        await plugin.EventBatchProcessingAsync(contexts);

        // Assert
        Assert.Equal(["Green Bay", "Irving"], contexts.Select(c => c.Event.GetLocation(_serializer, _logger)?.Locality));
    }

    [Fact]
    public async Task ReverseGeocodeLookup()
    {
        var service = GetService<IGeocodeService>();
        if (service is NullGeocodeService)
            return;

        Assert.True(GeoResult.TryParse(GREEN_BAY_COORDINATES, out var coordinates));
        var location = await service.ReverseGeocodeAsync(coordinates.Latitude.GetValueOrDefault(), coordinates.Longitude.GetValueOrDefault(), TestCancellationToken);
        Assert.Equal("US", location?.Country);
        Assert.Equal("WI", location?.Level1);
        Assert.Equal("Brown County", location?.Level2);
        Assert.Equal("Green Bay", location?.Locality);
    }

    [Fact]
    public async Task WillSetMultipleFromEmptyGeo()
    {
        var resolver = await GetResolverAsync(Log);
        if (resolver is NullGeoIpService)
            return;

        var plugin = new GeoPlugin(resolver, _serializer, _options, Log);

        var ev = new PersistentEvent();
        var greenBayEvent = new PersistentEvent();
        greenBayEvent.SetEnvironmentInfo(new EnvironmentInfo { IpAddress = GREEN_BAY_IP });
        var irvingEvent = new PersistentEvent();
        irvingEvent.SetEnvironmentInfo(new EnvironmentInfo { IpAddress = IRVING_IP });
        await plugin.EventBatchProcessingAsync(new List<EventContext> {
                new(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject()),
                new(greenBayEvent, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject()),
                new(irvingEvent, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject())
            });

        AssertCoordinatesAreEqual(GREEN_BAY_COORDINATES, greenBayEvent.Geo);
        var location = greenBayEvent.GetLocation(_serializer, _logger);
        Assert.Equal("US", location?.Country);
        Assert.Equal("WI", location?.Level1);
        Assert.Equal("Green Bay", location?.Locality);

        AssertCoordinatesAreEqual(IRVING_COORDINATES, irvingEvent.Geo);
        location = irvingEvent.GetLocation(_serializer, _logger);
        Assert.Equal("US", location?.Country);
        Assert.Equal("TX", location?.Level1);
        Assert.Equal("Irving", location?.Locality);
    }

    [Theory]
    [MemberData(nameof(IPData))]
    public async Task CanResolveIpAsync(string ip, bool canResolve)
    {
        var resolver = await GetResolverAsync(Log);
        if (resolver is NullGeoIpService)
            return;

        var result = await resolver.ResolveIpAsync(ip, TestCancellationToken);
        if (canResolve)
            Assert.NotNull(result);
        else
            Assert.Null(result);
    }

    [Fact]
    public async Task CanResolveIpFromCacheAsync()
    {
        var resolver = await GetResolverAsync(Log);
        if (resolver is NullGeoIpService)
            return;

        // Load the database
        await resolver.ResolveIpAsync("0.0.0.0", TestCancellationToken);

        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 1000; i++)
            Assert.NotNull(await resolver.ResolveIpAsync("8.8.4.4", TestCancellationToken));

        sw.Stop();
        Assert.InRange(sw.ElapsedMilliseconds, 0, 65);
    }

    /// <summary>
    /// Takes in 32.8489,-96.9667 and only checks to one decimal place.
    /// </summary>
    private static void AssertCoordinatesAreEqual(string expected, string? actual)
    {
        if (String.Equals(actual, expected))
            return;

        Assert.NotNull(actual);
        string[] actualParts = actual.Split(',');
        string[] expectedParts = expected.Split(',');
        if (actualParts.Length != expectedParts.Length || actualParts.Length != 2)
        {
            Assert.Equal(expected, actual);
            return;
        }

        Assert.Equal(Math.Round(Double.Parse(expectedParts[0]), 1), Math.Round(Double.Parse(actualParts[0]), 1));
        Assert.Equal(Math.Round(Double.Parse(expectedParts[1]), 1), Math.Round(Double.Parse(actualParts[1]), 1));
    }

    public static IEnumerable<object?[]> IPData => new List<object?[]> {
            new object?[] { null, false },
            new object?[] { "::1", false },
            new object?[] { "127.0.0.1", false },
            new object?[] { "10.0.0.0", false },
            new object?[] { "172.16.0.0", false },
            new object?[] { "172.31.255.255", false },
            new object?[] { "192.168.0.0", false },
            new object?[] { "8.8.4.4", true },
            new object?[] { "2001:4860:4860::8844", true }
        }.ToArray();

    [Fact]
    public async Task EventBatchProcessingAsync_EventsWithSameUnknownGeo_UseIpAddressOfPost()
    {
        // Arrange
        var resolver = new Mock<IGeoIpService>();
        resolver.Setup(r => r.ResolveIpAsync(GREEN_BAY_IP, It.IsAny<CancellationToken>())).ReturnsAsync(new GeoResult { Latitude = 44.5, Longitude = -88.1, Locality = "Green Bay" });
        var plugin = new GeoPlugin(resolver.Object, _serializer, _options, Log);
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var post = new EventPostInfo { IpAddress = GREEN_BAY_IP };
        List<EventContext> contexts = [new(new PersistentEvent { Geo = "unknown" }, organization, project, post), new(new PersistentEvent { Geo = "unknown" }, organization, project, post)];

        // Act
        await plugin.EventBatchProcessingAsync(contexts);

        // Assert
        Assert.All(contexts, c => Assert.Equal("Green Bay", c.Event.GetLocation(_serializer, _logger)?.Locality));
    }
}
