using Exceptionless.Core.Jobs.WorkItemHandlers;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.Core.Repositories;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Repositories;
using Foundatio.Serializer;
using Xunit;

namespace Exceptionless.Tests.Jobs.WorkItemHandlers;

public sealed class SetLocationFromGeoWorkItemHandlerTests : IntegrationTestsBase
{
    private readonly ICacheClient _cache;
    private readonly IEventRepository _eventRepository;
    private readonly SetLocationFromGeoWorkItemHandler _handler;
    private readonly ITextSerializer _serializer;

    public SetLocationFromGeoWorkItemHandlerTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _cache = GetService<ICacheClient>();
        _eventRepository = GetService<IEventRepository>();
        _handler = GetService<SetLocationFromGeoWorkItemHandler>();
        _serializer = GetService<ITextSerializer>();
    }

    [Fact]
    public async Task HandleItemAsync_WithSearchFields_KeepsEventSearchable()
    {
        // Arrange
        const string geo = "44.5241,-87.9056";
        const string parentId = "parent-event";
        var (_, events) = await CreateDataAsync(d => d.Event().TestProject().Geo(geo).Reference("parent", parentId).Mutate(e =>
        {
            e.Data!["plan"] = "enterprise";
            e.Data[Event.KnownDataKeys.Error] = new Error { Type = "System.TimeoutException", Message = "Timed out" };
        }));
        var geoCache = new ScopedCacheClient(_cache, "Geo");
        await geoCache.SetAsync(geo, new Location { Country = "US", Level1 = "WI", Locality = "Green Bay" });
        var workItem = new SetLocationFromGeoWorkItem { EventId = events.Single().Id, Geo = geo };
        await using var workItemLock = await _handler.GetWorkItemLockAsync(workItem, TestCancellationToken);
        Assert.NotNull(workItemLock);
        var context = new WorkItemContext(workItem, "test-job", workItemLock, TestCancellationToken, static (_, _) => Task.CompletedTask);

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
}
