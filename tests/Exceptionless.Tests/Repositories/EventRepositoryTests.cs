using System.Diagnostics;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Repositories;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Tests.Utility;
using Foundatio.Repositories;
using Foundatio.Repositories.Utility;
using Foundatio.Serializer;
using Xunit;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace Exceptionless.Tests.Repositories;

public sealed class EventRepositoryTests : IntegrationTestsBase
{
    private readonly List<Tuple<string, DateTime>> _ids = new();
    private readonly Exceptionless.Helpers.RandomEventGenerator _randomEventGenerator;
    private readonly EventData _eventData;
    private readonly IEventRepository _repository;
    private readonly StackData _stackData;
    private readonly IStackRepository _stackRepository;
    private readonly ITextSerializer _serializer;

    public EventRepositoryTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _randomEventGenerator = GetService<Exceptionless.Helpers.RandomEventGenerator>();
        _eventData = GetService<EventData>();
        _repository = GetService<IEventRepository>();
        _stackData = GetService<StackData>();
        _stackRepository = GetService<IStackRepository>();
        _serializer = GetService<ITextSerializer>();
    }

    [Fact]
    public async Task GetAsync()
    {
        Log.SetLogLevel<EventRepository>(LogLevel.Trace);
        var ev = await _repository.AddAsync(new PersistentEvent
        {
            CreatedUtc = DateTime.UtcNow,
            Date = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero),
            OrganizationId = TestConstants.OrganizationId,
            ProjectId = TestConstants.ProjectId,
            StackId = TestConstants.StackId,
            Type = Event.KnownTypes.Log,
            Count = Int32.MaxValue,
            Value = Decimal.MaxValue,
            Geo = "40,-70"
        });

        var actual = await _repository.GetByIdAsync(ev.Id);
        Assert.NotNull(actual);
        Assert.Equal(ev.Id, actual.Id);
        Assert.Equal(ev.Type, actual.Type);
        Assert.Equal(ev.OrganizationId, actual.OrganizationId);
        Assert.Equal(ev.ProjectId, actual.ProjectId);
        Assert.Equal(ev.StackId, actual.StackId);
        Assert.Equal(ev.Date, actual.Date);
        Assert.Equal(ev.Count, actual.Count);
        Assert.Equal(ev.Value, actual.Value);
        Assert.Equal(ev.Geo, actual.Geo);
    }

    [Fact(Skip = "Performance Testing")]
    public async Task GetAsyncPerformanceAsync()
    {
        var ev = await _repository.AddAsync(_randomEventGenerator.GeneratePersistent());
        await RefreshDataAsync();
        Assert.Equal(1, await _repository.CountAsync());

        var sw = Stopwatch.StartNew();
        const int MAX_ITERATIONS = 100;
        for (int i = 0; i < MAX_ITERATIONS; i++)
        {
            Assert.NotNull(await _repository.GetByIdAsync(ev.Id));
        }

        sw.Stop();
        _logger.LogInformation("{Duration:g}", sw.Elapsed);
    }

    [Fact]
    public async Task GetPagedAsync()
    {
        var events = new List<PersistentEvent>();
        for (int i = 0; i < 6; i++)
            events.Add(_eventData.GenerateEvent(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, stackId: TestConstants.StackId, occurrenceDate: DateTime.UtcNow.Subtract(TimeSpan.FromMinutes(i))));

        await _repository.AddAsync(events);
        await RefreshDataAsync();
        Assert.Equal(events.Count, await _repository.CountAsync());

        var results = await _repository.GetByOrganizationIdAsync(TestConstants.OrganizationId, o => o.PageNumber(2).PageLimit(2));
        Assert.Equal(2, results.Documents.Count);
        Assert.Equal(results.Documents.First().Id, events[2].Id);
        Assert.Equal(results.Documents.Last().Id, events[3].Id);

        results = await _repository.GetByOrganizationIdAsync(TestConstants.OrganizationId, o => o.PageNumber(3).PageLimit(2));
        Assert.Equal(2, results.Documents.Count);
        Assert.Equal(results.Documents.First().Id, events[4].Id);
        Assert.Equal(results.Documents.Last().Id, events[5].Id);
    }

    [Fact]
    public async Task GetPreviousEventIdInStackTestAsync()
    {
        await CreateDataAsync();
        Log.SetLogLevel<StackRepository>(LogLevel.Trace);
        Log.SetLogLevel<EventRepository>(LogLevel.Trace);

        _logger.LogDebug("Actual order:");
        foreach (var t in _ids)
            _logger.LogDebug("{Id}: {Date}", t.Item1, t.Item2.ToLongTimeString());

        _logger.LogDebug("");
        _logger.LogDebug("Sorted order:");
        var sortedIds = _ids.OrderBy(t => t.Item2.Ticks).ThenBy(t => t.Item1).ToList();
        foreach (var t in sortedIds)
            _logger.LogDebug("{Id}: {Date}", t.Item1, t.Item2.ToLongTimeString());

        _logger.LogDebug("");
        _logger.LogDebug("Tests:");
        await RefreshDataAsync();
        Assert.Equal(_ids.Count, await _repository.CountAsync());
        for (int i = 0; i < sortedIds.Count; i++)
        {
            _logger.LogDebug("Current - {Id}: {Date}", sortedIds[i].Item1, sortedIds[i].Item2.ToLongTimeString());
            var adjacentEvents = await _repository.GetPreviousAndNextEventIdsAsync(sortedIds[i].Item1);
            Assert.NotNull(adjacentEvents);
            if (i == 0)
                Assert.Null(adjacentEvents.Previous);
            else
                Assert.Equal(sortedIds[i - 1].Item1, adjacentEvents.Previous);
        }
    }

    [Fact]
    public async Task GetNextEventIdInStackTestAsync()
    {
        await CreateDataAsync();

        _logger.LogDebug("Actual order:");
        foreach (var t in _ids)
            _logger.LogDebug("{Id}: {Date}", t.Item1, t.Item2.ToLongTimeString());

        _logger.LogDebug("");
        _logger.LogDebug("Sorted order:");
        var sortedIds = _ids.OrderBy(t => t.Item2.Ticks).ThenBy(t => t.Item1).ToList();
        foreach (var t in sortedIds)
            _logger.LogDebug("{Id}: {Date}", t.Item1, t.Item2.ToLongTimeString());

        _logger.LogDebug("");
        _logger.LogDebug("Tests:");
        Assert.Equal(_ids.Count, await _repository.CountAsync());
        for (int i = 0; i < sortedIds.Count; i++)
        {
            _logger.LogDebug("Current - {Id}: {Date}", sortedIds[i].Item1, sortedIds[i].Item2.ToLongTimeString());
            var adjacentEvents = await _repository.GetPreviousAndNextEventIdsAsync(sortedIds[i].Item1);
            Assert.NotNull(adjacentEvents);
            string? nextId = adjacentEvents.Next;
            if (i == sortedIds.Count - 1)
                Assert.Null(nextId);
            else
                Assert.Equal(sortedIds[i + 1].Item1, nextId);
        }
    }

    [Fact]
    public async Task CanGetPreviousAndNextEventIdWithFilterTestAsync()
    {
        await CreateDataAsync();
        Log.SetLogLevel<StackRepository>(LogLevel.Trace);
        Log.SetLogLevel<EventRepository>(LogLevel.Trace);


        var sortedIds = _ids.OrderBy(t => t.Item2.Ticks).ThenBy(t => t.Item1).ToList();
        var result = await _repository.GetPreviousAndNextEventIdsAsync(sortedIds[1].Item1);
        Assert.NotNull(result);
        Assert.Equal(sortedIds[0].Item1, result.Previous);
        Assert.Equal(sortedIds[2].Item1, result.Next);
    }

    [Fact]
    public async Task GetByReferenceIdAsync()
    {
        string referenceId = ObjectId.GenerateNewId().ToString();
        await _repository.AddAsync(_eventData.GenerateEvents(3, TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId2, referenceId: referenceId).ToList(), o => o.ImmediateConsistency());

        var results = await _repository.GetByReferenceIdAsync(TestConstants.ProjectId, referenceId);
        Assert.True(results.Total > 0);
        Assert.NotNull(results.Documents.First());
        Assert.Equal(referenceId, results.Documents.First().ReferenceId);
    }

    [Fact]
    public async Task GetOpenSessionsAsync()
    {
        var firstEvent = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(35));

        var sessionLastActive35MinAgo = _eventData.GenerateEvent(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId2, occurrenceDate: firstEvent, type: Event.KnownTypes.Session, sessionId: "opensession", generateData: false);
        var sessionLastActive34MinAgo = _eventData.GenerateEvent(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId2, occurrenceDate: firstEvent, type: Event.KnownTypes.Session, sessionId: "opensession2", generateData: false);
        sessionLastActive34MinAgo.UpdateSessionStart(firstEvent.UtcDateTime.AddMinutes(1));
        var sessionLastActive5MinAgo = _eventData.GenerateEvent(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId2, occurrenceDate: firstEvent, type: Event.KnownTypes.Session, sessionId: "opensession3", generateData: false);
        sessionLastActive5MinAgo.UpdateSessionStart(firstEvent.UtcDateTime.AddMinutes(30));
        var closedSession = _eventData.GenerateEvent(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId2, occurrenceDate: firstEvent, type: Event.KnownTypes.Session, sessionId: "opensession", generateData: false);
        closedSession.UpdateSessionStart(firstEvent.UtcDateTime.AddMinutes(5), true);

        var events = new List<PersistentEvent> {
                sessionLastActive35MinAgo,
                sessionLastActive34MinAgo,
                sessionLastActive5MinAgo,
                closedSession
            };

        await _repository.AddAsync(events, o => o.ImmediateConsistency());

        var results = await _repository.GetOpenSessionsAsync(DateTime.UtcNow.SubtractMinutes(30));
        Assert.Equal(3, results.Total);
    }

    [Fact]
    public async Task GetOpenSessionsAsync_WithSearchFields_ReturnsSearchFields()
    {
        // Arrange
        var sessionStart = await AddSearchableEventAsync(Event.KnownTypes.Session);

        // Act
        var results = await _repository.GetOpenSessionsAsync(DateTime.UtcNow);

        // Assert
        var openSession = Assert.Single(results.Documents);
        Assert.Equal(sessionStart.Id, openSession.Id);
        Assert.Equal("enterprise", openSession.Idx?["plan-s"]?.ToString());
        Assert.False(openSession.Data!.ContainsKey("error"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateSessionStartLastActivityAsync_WithSessionStart_UpdatesSessionAndKeepsSearchFields(bool isSessionEnd)
    {
        // Arrange
        var sessionStart = await AddSearchableEventAsync(Event.KnownTypes.Session);

        // Act
        var result = await _repository.UpdateSessionStartLastActivityAsync([new SessionStartActivity(sessionStart.Id, sessionStart.Date.UtcDateTime.AddMinutes(1), isSessionEnd)]);

        // Assert
        Assert.Contains(sessionStart.Id, result.UpdatedIds);
        var updated = await _repository.GetByIdAsync(sessionStart.Id, o => o.IncludeSearchFields());
        Assert.NotNull(updated);
        Assert.Equal(60, updated.Value);
        Assert.Equal(isSessionEnd, updated.HasSessionEndTime());
        Assert.Equal("enterprise", updated.Idx?["plan-s"]?.ToString());
        Assert.Equal(isSessionEnd, updated.Idx?.ContainsKey($"{Event.KnownDataKeys.SessionEnd}-d"));
    }

    [Fact]
    public async Task GetByIdAsync_IncludeSearchFields_LoadsSearchFieldsWithoutDerivedError()
    {
        // Arrange
        var ev = await AddSearchableEventAsync(Event.KnownTypes.Error);

        // Act
        var actual = await _repository.GetByIdAsync(ev.Id, o => o.IncludeSearchFields());

        // Assert
        Assert.NotNull(actual);
        Assert.Equal("enterprise", actual.Idx?["plan-s"]?.ToString());
        Assert.True(actual.Data!.ContainsKey(Event.KnownDataKeys.Error));
        Assert.False(actual.Data.ContainsKey("error"));
    }

    private Task<PersistentEvent> AddSearchableEventAsync(string type)
    {
        var ev = _eventData.GenerateEvent(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId2, occurrenceDate: DateTimeOffset.UtcNow.AddMinutes(-10), type: type, generateData: false);
        ev.Value = 0;
        ev.Data![Event.KnownDataKeys.Error] = new Error { Type = "System.TimeoutException", Message = "Timed out" };
        ev.Data["plan"] = "enterprise";
        ev.CopyDataToIndex();

        return _repository.AddAsync(ev, o => o.ImmediateConsistency());
    }

    [Fact]
    public async Task RemoveAllByOrganizationAndClientIpAsync_WithDateRange_RemovesMatchingEvents()
    {
        // Arrange
        const string _clientIpAddress = "123.123.12.255";
        const int NUMBER_OF_EVENTS_TO_CREATE = 50;

        var events = _eventData.GenerateEvents(NUMBER_OF_EVENTS_TO_CREATE, TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId2, startDate: DateTime.UtcNow.SubtractDays(2), endDate: DateTime.UtcNow).ToList();
        events.ForEach(e => e.AddRequestInfo(new RequestInfo { ClientIpAddress = _clientIpAddress }));
        await _repository.AddAsync(events, o => o.ImmediateConsistency());

        events = (await _repository.GetByProjectIdAsync(TestConstants.ProjectId, o => o.PageLimit(NUMBER_OF_EVENTS_TO_CREATE))).Documents.ToList();
        Assert.Equal(NUMBER_OF_EVENTS_TO_CREATE, events.Count);
        events.ForEach(e =>
        {
            var ri = e.GetRequestInfo(_serializer, _logger);
            Assert.NotNull(ri);
            Assert.Equal(_clientIpAddress, ri.ClientIpAddress);
        });

        var startUtc = TimeProvider.GetUtcNow().UtcDateTime.SubtractDays(3);
        var endUtc = TimeProvider.GetUtcNow().UtcDateTime.AddDays(2);

        // Act
        await _repository.RemoveAllByOrganizationAndClientIpAsync(TestConstants.OrganizationId, _clientIpAddress, startUtc, endUtc, o => o.ImmediateConsistency());

        // Assert
        events = (await _repository.GetByProjectIdAsync(TestConstants.ProjectId, o => o.PageLimit(NUMBER_OF_EVENTS_TO_CREATE))).Documents.ToList();
        Assert.Empty(events);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task RemoveAllByProjectAndClientIpAsync_WithProjectScope_PreservesOtherScopesAndFilters(bool hasStart, bool hasEnd)
    {
        // Arrange
        const string clientIpAddress = "203.0.113.10";
        var endUtc = TimeProvider.GetUtcNow().UtcDateTime.AddMinutes(-5);
        var startUtc = endUtc.AddMinutes(-5);
        var insideUtc = startUtc.AddMinutes(1);

        PersistentEvent CreateEvent(string organizationId, string projectId, string ip, DateTime dateUtc)
        {
            var ev = _eventData.GenerateEvent(organizationId, projectId, TestConstants.StackId2,
                occurrenceDate: dateUtc, generateData: false);
            ev.AddRequestInfo(new RequestInfo { ClientIpAddress = ip });
            return ev;
        }

        var matching = CreateEvent(TestConstants.OrganizationId, TestConstants.ProjectId, clientIpAddress, insideUtc);
        var otherProject = CreateEvent(TestConstants.OrganizationId, TestConstants.ProjectIdWithNoRoles, clientIpAddress, insideUtc);
        var otherOrganization = CreateEvent(TestConstants.OrganizationId2, TestConstants.ProjectId, clientIpAddress, insideUtc);
        var otherIp = CreateEvent(TestConstants.OrganizationId, TestConstants.ProjectId, "203.0.113.11", insideUtc);
        var before = CreateEvent(TestConstants.OrganizationId, TestConstants.ProjectId, clientIpAddress, startUtc.AddMinutes(-1));
        var after = CreateEvent(TestConstants.OrganizationId, TestConstants.ProjectId, clientIpAddress, endUtc.AddMinutes(1));
        await _repository.AddAsync([matching, otherProject, otherOrganization, otherIp, before, after], o => o.ImmediateConsistency());

        // Act
        long deleted = await _repository.RemoveAllByProjectAndClientIpAsync(TestConstants.OrganizationId, TestConstants.ProjectId,
            clientIpAddress, hasStart ? startUtc : null, hasEnd ? endUtc : null, o => o.ImmediateConsistency());

        // Assert
        Assert.Equal(1 + (hasStart ? 0 : 1) + (hasEnd ? 0 : 1), deleted);
        Assert.Null(await _repository.GetByIdAsync(matching.Id));
        foreach (var preserved in new[] { otherProject, otherOrganization, otherIp })
        {
            Assert.NotNull(await _repository.GetByIdAsync(preserved.Id));
        }
        Assert.Equal(hasStart, await _repository.GetByIdAsync(before.Id) is not null);
        Assert.Equal(hasEnd, await _repository.GetByIdAsync(after.Id) is not null);
    }

    private async Task CreateDataAsync()
    {
        var baseDate = DateTime.UtcNow.SubtractHours(1);
        var occurrenceDateStart = baseDate.AddMinutes(-30);
        var occurrenceDateMid = baseDate;
        var occurrenceDateEnd = baseDate.AddMinutes(30);

        await _stackRepository.AddAsync(_stackData.GenerateStack(id: TestConstants.StackId, organizationId: TestConstants.OrganizationId, projectId: TestConstants.ProjectId), o => o.ImmediateConsistency());

        var occurrenceDates = new List<DateTime> {
                occurrenceDateStart,
                occurrenceDateEnd,
                baseDate.AddMinutes(-10),
                baseDate.AddMinutes(-20),
                occurrenceDateMid,
                occurrenceDateMid,
                occurrenceDateMid,
                baseDate.AddMinutes(20),
                baseDate.AddMinutes(10),
                baseDate.AddSeconds(1),
                occurrenceDateEnd,
                occurrenceDateStart
            };

        foreach (var date in occurrenceDates)
        {
            var ev = await _repository.AddAsync(_eventData.GenerateEvent(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, stackId: TestConstants.StackId, occurrenceDate: date), o => o.ImmediateConsistency());
            _ids.Add(Tuple.Create(ev.Id, date));
        }
    }

    [Theory]
    [InlineData(Event.KnownTypes.Session, false, true)]
    [InlineData(Event.KnownTypes.Session, true, true)]
    [InlineData(Event.KnownTypes.Log, false, false)]
    public async Task UpdateSessionStartLastActivityAsync_EventType_OnlyUpdatesSessionStart(string type, bool isSessionEnd, bool expected)
    {
        // Arrange
        var ev = _eventData.GenerateEvent(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId2, occurrenceDate: DateTimeOffset.UtcNow.AddMinutes(-10), type: type, generateData: false, value: 0);
        await _repository.AddAsync(ev, o => o.ImmediateConsistency());

        // Act
        var result = await _repository.UpdateSessionStartLastActivityAsync([new SessionStartActivity(ev.Id, ev.Date.UtcDateTime.AddMinutes(1), isSessionEnd)]);

        // Assert
        Assert.Equal(expected, result.UpdatedIds.Contains(ev.Id));
        var actual = await _repository.GetByIdAsync(ev.Id);
        Assert.Equal((expected ? 60m : 0m, isSessionEnd), (actual!.Value, actual.HasSessionEndTime()));
    }

    [Fact]
    public async Task UpdateSessionStartLastActivityAsync_UnknownId_ReturnsNoIds()
    {
        // Arrange
        string unknownId = ObjectId.GenerateNewId().ToString();

        // Act
        var result = await _repository.UpdateSessionStartLastActivityAsync([new SessionStartActivity(unknownId, DateTime.UtcNow, false)]);

        // Assert
        Assert.Empty(result.UpdatedIds);
        Assert.Empty(result.UnreadableIds);
    }

    [Fact]
    public async Task UpdateSessionStartLastActivityAsync_EventIsMissingFromFirstRead_UpdatesEventAndKeepsSearchFields()
    {
        // Arrange
        var events = Enumerable.Range(0, 2).Select(_ => _eventData.GenerateEvent(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId2, occurrenceDate: DateTimeOffset.UtcNow.AddMinutes(-10), type: Event.KnownTypes.Session, generateData: false, value: 0)).ToList();
        events[1].Id = ObjectId.GenerateNewId(events[1].Date.UtcDateTime).ToString();
        events[1].Data!["plan"] = "enterprise";
        events[1].CopyDataToIndex();
        await _repository.AddAsync(events[0], o => o.ImmediateConsistency());
        using var handler = Assert.IsType<EventRepository>(_repository).BeforeGet.AddHandler(async (_, args) =>
        {
            // The second event only exists once it is read on its own.
            if (args.Ids.Count is 1)
                await _repository.AddAsync(events[1], o => o.ImmediateConsistency());
        });

        // Act
        var result = await _repository.UpdateSessionStartLastActivityAsync(events.Select(ev => new SessionStartActivity(ev.Id, ev.Date.UtcDateTime.AddMinutes(1), false)).ToList());
        handler.Dispose();

        // Assert
        Assert.Equal(events.Select(ev => ev.Id).Order(StringComparer.Ordinal), result.UpdatedIds.Order(StringComparer.Ordinal));
        Assert.Empty(result.UnreadableIds);
        var updated = await _repository.GetByIdAsync(events[1].Id, o => o.IncludeSearchFields());
        Assert.Equal("enterprise", updated?.Idx?["plan-s"]?.ToString());
    }
}
