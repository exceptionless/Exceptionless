using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using Exceptionless.Core;
using Exceptionless.Core.Billing;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Billing;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Plugins.EventParser;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Plugins.EventProcessor.Default;
using Exceptionless.Core.Plugins.Formatting;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Repositories.Configuration;
using Exceptionless.Core.Services;
using Exceptionless.Core.Utility;
using Exceptionless.Core.Validation;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Lock;
using Foundatio.Messaging;
using Foundatio.Queues;
using Foundatio.Repositories;
using Foundatio.Repositories.Exceptions;
using Foundatio.Repositories.Extensions;
using Foundatio.Serializer;
using Foundatio.Storage;
using McSherry.SemanticVersioning;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;
using DataDictionary = Exceptionless.Core.Models.DataDictionary;

namespace Exceptionless.Tests.Pipeline;

public sealed class EventPipelineTests : IntegrationTestsBase
{
    private readonly EventPipeline _pipeline;
    private readonly EventData _eventData;
    private readonly IEventRepository _eventRepository;
    private readonly IStackRepository _stackRepository;
    private readonly StackService _stackService;
    private readonly OrganizationData _organizationData;
    private readonly IOrganizationRepository _organizationRepository;
    private readonly ProjectData _projectData;
    private readonly IProjectRepository _projectRepository;
    private readonly UserData _userData;
    private readonly IUserRepository _userRepository;
    private readonly BillingManager _billingManager;
    private readonly BillingPlans _plans;
    private readonly ITextSerializer _serializer;

    public EventPipelineTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _eventData = GetService<EventData>();
        _eventRepository = GetService<IEventRepository>();
        _stackRepository = GetService<IStackRepository>();
        _stackService = GetService<StackService>();
        _organizationData = GetService<OrganizationData>();
        _organizationRepository = GetService<IOrganizationRepository>();
        _projectData = GetService<ProjectData>();
        _projectRepository = GetService<IProjectRepository>();
        _userData = GetService<UserData>();
        _userRepository = GetService<IUserRepository>();
        _pipeline = GetService<EventPipeline>();
        _billingManager = GetService<BillingManager>();
        _plans = GetService<BillingPlans>();
        _serializer = GetService<ITextSerializer>();
    }

    protected override async Task ResetDataAsync()
    {
        await base.ResetDataAsync();
        await CreateProjectDataAsync();
    }

    [Fact]
    public async Task NoFutureEventsAsync()
    {
        var localTime = DateTime.UtcNow;
        var ev = GenerateEvent(localTime.AddMinutes(10));

        var context = await _pipeline.RunAsync(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.False(context.HasError, context.ErrorMessage);

        ev = await _eventRepository.GetByIdAsync(ev.Id);
        Assert.NotNull(ev);
        Assert.True(ev.Date < localTime.AddMinutes(10));
        Assert.True(ev.Date - localTime < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public Task CreateAutoSessionAsync()
    {
        return CreateAutoSessionInternalAsync(DateTimeOffset.Now);
    }

    [Fact]
    public async Task RunAsync_SameUserInDifferentEnvironments_SharesStackAndSeparatesAutomaticSessions()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var production = GenerateEvent(DateTimeOffset.Now.AddMinutes(-3), "same-user");
        production.Environment = " Production ";
        var staging = GenerateEvent(DateTimeOffset.Now.AddMinutes(-2), "same-user");
        staging.Data![Event.KnownDataKeys.Error] = production.Data![Event.KnownDataKeys.Error];
        staging.Environment = "staging";
        var laterProduction = GenerateEvent(DateTimeOffset.Now.AddMinutes(-1), "same-user");
        laterProduction.Data![Event.KnownDataKeys.Error] = production.Data[Event.KnownDataKeys.Error];
        laterProduction.Environment = "PRODUCTION";

        // Act
        var contexts = new List<EventContext>();
        foreach (var ev in new[] { production, staging, laterProduction })
            contexts.Add(await _pipeline.RunAsync(ev, organization, project));

        await RefreshDataAsync();
        var sessions = await _eventRepository.FindAsync(query => query.FilterExpression("type:session"));

        // Assert
        foreach (var context in contexts)
        {
            Assert.False(context.HasError, context.ErrorMessage);
            Assert.True(context.IsProcessed);
        }

        Assert.Equal(production.StackId, staging.StackId);
        Assert.Equal(production.GetSessionId(), laterProduction.GetSessionId());
        Assert.NotEqual(production.GetSessionId(), staging.GetSessionId());
        Assert.Equal("Production", production.Environment);
        Assert.Equal("PRODUCTION", laterProduction.Environment);
        Assert.Equal(2, sessions.Total);
        Assert.Equal(new[] { "Production", "staging" }, sessions.Documents.Select(ev => ev.Environment).Order(StringComparer.Ordinal).ToArray());
    }

    private async Task CreateAutoSessionInternalAsync(DateTimeOffset date)
    {
        var ev = GenerateEvent(date, "blake@exceptionless.io");
        var context = await _pipeline.RunAsync(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.False(context.HasError, context.ErrorMessage);
        Assert.False(context.IsCancelled);
        Assert.True(context.IsProcessed);

        await RefreshDataAsync();
        var events = await _eventRepository.FindAsync(q => q.SortExpression(EventIndex.Alias.Date));
        Assert.Equal(2, events.Total);
        Assert.Single(events.Documents.Where(e => !String.IsNullOrEmpty(e.GetSessionId())).Select(e => e.GetSessionId()).Distinct());

        var sessionStart = events.Documents.First(e => e.IsSessionStart());
        Assert.Equal(0, sessionStart.Value);
        Assert.False(sessionStart.HasSessionEndTime());
    }

    [Fact]
    public async Task CanUpdateExistingAutoSessionAsync()
    {
        var startDate = DateTimeOffset.Now.SubtractMinutes(5);
        await CreateAutoSessionInternalAsync(startDate);

        var ev = GenerateEvent(startDate.AddMinutes(4), "blake@exceptionless.io");

        var context = await _pipeline.RunAsync(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.False(context.HasError, context.ErrorMessage);
        Assert.False(context.IsCancelled);
        Assert.True(context.IsProcessed);

        await RefreshDataAsync();
        var events = await _eventRepository.FindAsync(q => q.SortExpression(EventIndex.Alias.Date));
        Assert.Equal(3, events.Total);
        Assert.Single(events.Documents.Where(e => !String.IsNullOrEmpty(e.GetSessionId())).Select(e => e.GetSessionId()).Distinct());

        var sessionStart = events.Documents.Single(e => e.IsSessionStart());
        Assert.Equal(240, sessionStart.Value);
        Assert.False(sessionStart.HasSessionEndTime());
    }

    [Fact]
    public async Task IgnoreAutoSessionsWithoutIdentityAsync()
    {
        var ev = GenerateEvent(DateTimeOffset.Now);
        var context = await _pipeline.RunAsync(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.False(context.HasError, context.ErrorMessage);
        Assert.False(context.IsCancelled);
        Assert.True(context.IsProcessed);

        await RefreshDataAsync();
        var events = await _eventRepository.FindAsync(q => q.SortExpression(EventIndex.Alias.Date));
        Assert.Equal(1, events.Total);
        Assert.Equal(0, events.Documents.Count(e => e.IsSessionStart()));
        Assert.Empty(events.Documents.Where(e => !String.IsNullOrEmpty(e.GetSessionId())).Select(e => e.GetSessionId()).Distinct());
    }

    [Fact]
    public async Task CreateAutoSessionStartEventsAsync()
    {
        var firstEventDate = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(5));
        var events = new List<PersistentEvent> {
                GenerateEvent(firstEventDate, "blake@exceptionless.io"),
                GenerateEvent(firstEventDate.AddSeconds(10), "blake@exceptionless.io", Event.KnownTypes.SessionEnd),
                GenerateEvent(firstEventDate.AddSeconds(20), "blake@exceptionless.io"),
                GenerateEvent(firstEventDate.AddSeconds(30), "blake@exceptionless.io", Event.KnownTypes.SessionEnd),
            };

        var contexts = await _pipeline.RunAsync(events, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.DoesNotContain(contexts, c => c.HasError);
        Assert.DoesNotContain(contexts, c => c.IsCancelled);
        Assert.Contains(contexts, c => c.IsProcessed);

        await RefreshDataAsync();
        var results = await _eventRepository.FindAsync(q => q.SortExpression(EventIndex.Alias.Date));
        Assert.Equal(6, results.Total);
        Assert.Equal(2, results.Documents.Where(e => !String.IsNullOrEmpty(e.GetSessionId())).Select(e => e.GetSessionId()).Distinct().Count());
        Assert.Equal(2, results.Documents.Count(e => e.IsSessionEnd()));

        var sessionStarts = results.Documents.Where(e => e.IsSessionStart()).ToList();
        Assert.Equal(2, sessionStarts.Count);
        foreach (var sessionStart in sessionStarts)
        {
            Assert.Equal(10, sessionStart.Value);
            Assert.True(sessionStart.HasSessionEndTime());
        }
    }

    [Fact]
    public async Task UpdateAutoMultipleSessionStartEventDurationsAsync()
    {
        var firstEventDate = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(5));
        var events = new List<PersistentEvent> {
                GenerateEvent(firstEventDate, "blake@exceptionless.io", Event.KnownTypes.Session),
                GenerateEvent(firstEventDate.AddSeconds(10), "blake@exceptionless.io", Event.KnownTypes.Session),
            };

        var contexts = await _pipeline.RunAsync(events, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.DoesNotContain(contexts, c => c.HasError);
        Assert.Equal(1, contexts.Count(c => c.IsCancelled));
        Assert.Contains(contexts, c => c.IsProcessed);

        await RefreshDataAsync();
        var results = await _eventRepository.FindAsync(q => q.SortExpression(EventIndex.Alias.Date));
        Assert.Equal(1, results.Total);
        Assert.Single(results.Documents.Where(e => !String.IsNullOrEmpty(e.GetSessionId())).Select(e => e.GetSessionId()).Distinct());
        Assert.Equal(0, results.Documents.Count(e => e.IsSessionEnd()));

        var sessionStart = results.Documents.Single(e => e.IsSessionStart());
        Assert.Equal(10, sessionStart.Value);
        Assert.False(sessionStart.HasSessionEndTime());
    }

    [Fact]
    public async Task UpdateAutoSessionLastActivityAsync()
    {
        var firstEventDate = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(5));
        var lastEventDate = firstEventDate.Add(TimeSpan.FromMinutes(1));

        var events = new List<PersistentEvent> {
                GenerateEvent(firstEventDate, "blake@exceptionless.io"),
                GenerateEvent(firstEventDate.AddSeconds(10), "blake@exceptionless.io"),
                GenerateEvent(lastEventDate, "blake@exceptionless.io"),
                GenerateEvent(lastEventDate, "blake@exceptionless.io", Event.KnownTypes.SessionEnd),
                GenerateEvent(lastEventDate),
                GenerateEvent(firstEventDate, "eric@exceptionless.io"),
                GenerateEvent(firstEventDate.AddSeconds(30), "eric@exceptionless.io", Event.KnownTypes.Session),
                GenerateEvent(lastEventDate, "eric@exceptionless.io")
            };

        var contexts = await _pipeline.RunAsync(events, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.DoesNotContain(contexts, c => c.HasError);
        Assert.DoesNotContain(contexts, c => c.IsCancelled);
        Assert.Contains(contexts, c => c.IsProcessed);

        await RefreshDataAsync();
        var results = await _eventRepository.GetAllAsync(o => o.PageLimit(15));
        Assert.Equal(9, results.Total);
        Assert.Equal(2, results.Documents.Where(e => !String.IsNullOrEmpty(e.GetSessionId())).Select(e => e.GetSessionId()).Distinct().Count());
        Assert.Equal(1, results.Documents.Count(e => e.IsSessionEnd() && e.GetUserIdentity(_serializer, _logger)?.Identity == "blake@exceptionless.io"));
        Assert.Single(results.Documents.Where(e => !String.IsNullOrEmpty(e.GetSessionId()) && e.GetUserIdentity(_serializer, _logger)?.Identity == "eric@exceptionless.io").Select(e => e.GetSessionId()).Distinct());
        Assert.Equal(1, results.Documents.Count(e => String.IsNullOrEmpty(e.GetSessionId())));
        Assert.Equal(1, results.Documents.Count(e => e.IsSessionEnd()));

        var sessionStarts = results.Documents.Where(e => e.IsSessionStart()).ToList();
        Assert.Equal(2, sessionStarts.Count);

        var firstUserSessionStartEvents = sessionStarts.Single(e => e.GetUserIdentity(_serializer, _logger)?.Identity == "blake@exceptionless.io");
        Assert.Equal((decimal)(lastEventDate - firstEventDate).TotalSeconds, firstUserSessionStartEvents.Value);
        Assert.True(firstUserSessionStartEvents.HasSessionEndTime());

        var secondUserSessionStartEvents = sessionStarts.Single(e => e.GetUserIdentity(_serializer, _logger)?.Identity == "eric@exceptionless.io");
        Assert.Equal((decimal)(lastEventDate - firstEventDate).TotalSeconds, secondUserSessionStartEvents.Value);
        Assert.False(secondUserSessionStartEvents.HasSessionEndTime());
    }

    [Fact]
    public async Task RunAsync_ManySessionsInOneBatch_UpdatesAndCreatesEachSession()
    {
        // Arrange
        var startDate = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(5));
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var contexts = await _pipeline.RunAsync([
            GenerateEvent(startDate, "active@exceptionless.io"),
            GenerateEvent(startDate, "ending@exceptionless.io"),
            GenerateEvent(startDate, sessionId: "existing-session")
        ], organization, project);
        await RefreshDataAsync();

        // Act
        contexts.AddRange(await _pipeline.RunAsync([
            GenerateEvent(startDate.AddSeconds(30), "active@exceptionless.io"),
            GenerateEvent(startDate.AddSeconds(20), "ending@exceptionless.io"),
            GenerateEvent(startDate.AddSeconds(40), "ending@exceptionless.io", Event.KnownTypes.SessionEnd),
            GenerateEvent(startDate.AddSeconds(10), "new@exceptionless.io"),
            GenerateEvent(startDate.AddSeconds(25), "new@exceptionless.io"),
            GenerateEvent(startDate.AddSeconds(5), "returning@exceptionless.io"),
            GenerateEvent(startDate.AddSeconds(15), "returning@exceptionless.io", Event.KnownTypes.SessionEnd),
            GenerateEvent(startDate.AddSeconds(20), "returning@exceptionless.io"),
            GenerateEvent(startDate.AddSeconds(50), sessionId: "existing-session"),
            GenerateEvent(startDate.AddSeconds(12), sessionId: "new-session"),
            GenerateEvent(startDate.AddSeconds(18), sessionId: "new-session")
        ], organization, project));
        await RefreshDataAsync();

        // The next batch only finds the sessions created above when the previous batch remembered them.
        contexts.AddRange(await _pipeline.RunAsync([
            GenerateEvent(startDate.AddSeconds(60), "new@exceptionless.io"),
            GenerateEvent(startDate.AddSeconds(30), "returning@exceptionless.io"),
            GenerateEvent(startDate.AddSeconds(32), sessionId: "new-session")
        ], organization, project));
        await _stackService.SaveStackUsagesAsync(cancellationToken: TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        Assert.DoesNotContain(contexts, c => c.HasError || c.IsCancelled);
        var results = await _eventRepository.GetAllAsync(o => o.PageLimit(50));
        Assert.Equal(contexts.Count + 7, results.Total);

        var sessionStarts = results.Documents.Where(e => e.IsSessionStart()).ToList();
        Assert.Equal([
            ("active@exceptionless.io", 30m, false),
            ("ending@exceptionless.io", 40m, true),
            ("existing-session", 50m, false),
            ("new-session", 20m, false),
            ("new@exceptionless.io", 50m, false),
            ("returning@exceptionless.io", 10m, true),
            ("returning@exceptionless.io", 10m, false)
        ], sessionStarts
            .Select(e => (Name: e.GetUserIdentity(_serializer, _logger)?.Identity ?? e.GetSessionId()!, Duration: e.Value.GetValueOrDefault(), HasEnded: e.HasSessionEndTime()))
            .OrderBy(s => s.Name, StringComparer.Ordinal).ThenByDescending(s => s.HasEnded));
        Assert.Equal(7, sessionStarts.Select(e => e.GetSessionId()).Distinct(StringComparer.Ordinal).Count());

        var sessionStack = await _stackRepository.GetByIdAsync(Assert.Single(sessionStarts.Select(e => e.StackId).Distinct(StringComparer.Ordinal)));
        Assert.NotNull(sessionStack);
        Assert.Equal(7, sessionStack.TotalOccurrences);
    }

    [Fact]
    public async Task RunAsync_InvalidSessionIdInBatch_StillStartsOtherSession()
    {
        // Arrange
        var startDate = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(5));
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var invalidEvent = GenerateEvent(startDate);
        invalidEvent.Data = new DataDictionary { { "@ref:session", "short" } };

        // Act
        var contexts = await _pipeline.RunAsync([GenerateEvent(startDate, sessionId: "valid-session"), invalidEvent], organization, project);
        await RefreshDataAsync();

        // Assert
        Assert.All(contexts, c => Assert.True(c.IsProcessed, c.ErrorMessage));
        var results = await _eventRepository.GetAllAsync(o => o.PageLimit(10));
        Assert.Equal(3, results.Total);
        Assert.Equal("valid-session", Assert.Single(results.Documents, e => e.IsSessionStart()).GetSessionId());
    }

    [Fact]
    public async Task EventBatchProcessingAsync_OnlySomeStartEventsAreSavedTogether_CreatesOneStartEventPerSession()
    {
        // Arrange
        var startDate = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(5));
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var repository = DispatchProxy.Create<IEventRepository, PartialAddProxy>();
        ((PartialAddProxy)(object)repository).Inner = _eventRepository;
        var plugin = ActivatorUtilities.CreateInstance<SessionPlugin>(GetService<IServiceProvider>(), repository);
        List<EventContext> CreateContexts(DateTimeOffset date) =>
        [
            new(GenerateEvent(date, "first@exceptionless.io"), organization, project),
            new(GenerateEvent(date, "second@exceptionless.io"), organization, project),
            new(GenerateEvent(date, sessionId: "first-session"), organization, project),
            new(GenerateEvent(date, sessionId: "second-session"), organization, project)
        ];
        var firstBatch = CreateContexts(startDate);
        var secondBatch = CreateContexts(startDate.AddSeconds(10));

        // Act
        await plugin.EventBatchProcessingAsync(firstBatch);
        await plugin.EventBatchProcessingAsync(secondBatch);
        await RefreshDataAsync();

        // Assert
        Assert.Equal(firstBatch.Select(c => c.Event.GetSessionId()), secondBatch.Select(c => c.Event.GetSessionId()));
        var results = await _eventRepository.GetAllAsync(o => o.PageLimit(10));
        Assert.Equal(firstBatch.Select(c => c.Event.GetSessionId()).Order(StringComparer.Ordinal), results.Documents.Select(e => e.GetSessionId()).Order(StringComparer.Ordinal));
        Assert.All(results.Documents, e => Assert.Equal((true, 10m), (e.IsSessionStart(), e.Value)));
    }

    [Theory]
    [InlineData(false)] // Elasticsearch keeps rejecting the first events, but saved the last one with the request for all events.
    [InlineData(true)] // The first events are invalid, so nothing is saved with the request for all events.
    public async Task EventBatchProcessingAsync_FirstStartEventsCannotBeSaved_CreatesOneStartEventForLastSession(bool isInvalid)
    {
        // Arrange
        string[] sessionIds = ["session-1", "session-2", "session-3", "session-4"];
        var startDate = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(5));
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var repository = DispatchProxy.Create<IEventRepository, PartialAddProxy>();
        var proxy = (PartialAddProxy)(object)repository;
        proxy.Inner = _eventRepository;
        proxy.IsSaved = ev => String.Equals(ev.GetSessionId(), sessionIds[^1], StringComparison.Ordinal);
        proxy.SelectSavedTogether = events => isInvalid ? [] : events.Where(proxy.IsSaved);
        proxy.SaveError = isInvalid ? new MiniValidatorException(new Dictionary<string, string[]>()) : new DocumentException("The event could not be saved");
        var plugin = ActivatorUtilities.CreateInstance<SessionPlugin>(GetService<IServiceProvider>(), repository);
        List<EventContext> CreateContexts(DateTimeOffset date) => sessionIds.Select(id => new EventContext(GenerateEvent(date, sessionId: id), organization, project)).ToList();

        // Act
        await plugin.EventBatchProcessingAsync(CreateContexts(startDate));
        await plugin.EventBatchProcessingAsync(CreateContexts(startDate.AddSeconds(10)));
        await RefreshDataAsync();

        // Assert
        var results = await _eventRepository.GetAllAsync(o => o.PageLimit(10));
        var sessionStart = Assert.Single(results.Documents);
        Assert.Equal((sessionIds[^1], 10m), (sessionStart.GetSessionId(), sessionStart.Value));
    }

    [Fact]
    public async Task EventBatchProcessingAsync_StackOfNewSessionCannotBeLoaded_UpdatesExistingSession()
    {
        // Arrange
        var startDate = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(5));
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        await _pipeline.RunAsync(GenerateEvent(startDate, sessionId: "existing-session"), organization, project);
        await RefreshDataAsync();

        var stackRepository = new Mock<IStackRepository>();
        stackRepository.Setup(r => r.GetStackBySignatureHashAsync(project.Id, It.IsAny<string>())).ThrowsAsync(new DocumentException("Elasticsearch is not available"));
        var services = GetService<IServiceProvider>();
        var assignToStack = ActivatorUtilities.CreateInstance<AssignToStackAction>(services, stackRepository.Object);
        var plugin = ActivatorUtilities.CreateInstance<SessionPlugin>(services, assignToStack);

        // Act
        await plugin.EventBatchProcessingAsync([
            new EventContext(GenerateEvent(startDate.AddSeconds(10), sessionId: "new-session"), organization, project),
            new EventContext(GenerateEvent(startDate.AddSeconds(10), sessionId: "existing-session"), organization, project)
        ]);
        await RefreshDataAsync();

        // Assert
        var results = await _eventRepository.GetAllAsync(o => o.PageLimit(10));
        var sessionStart = Assert.Single(results.Documents, e => e.IsSessionStart());
        Assert.Equal(("existing-session", 10m), (sessionStart.GetSessionId(), sessionStart.Value));
    }

    [Fact]
    public async Task EventBatchProcessingAsync_UpdateFailsAfterSavingSessionEnd_DoesNotReopenSession()
    {
        // Arrange
        var startDate = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(5));
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        await _pipeline.RunAsync(GenerateEvent(startDate, sessionId: "ended-session"), organization, project);
        await RefreshDataAsync();

        var repository = DispatchProxy.Create<IEventRepository, FailAfterUpdateProxy>();
        ((FailAfterUpdateProxy)(object)repository).Inner = _eventRepository;
        var failingPlugin = ActivatorUtilities.CreateInstance<SessionPlugin>(GetService<IServiceProvider>(), repository);

        // Act
        await failingPlugin.EventBatchProcessingAsync([new EventContext(GenerateEvent(startDate.AddSeconds(10), type: Event.KnownTypes.SessionEnd, sessionId: "ended-session"), organization, project)]);
        await _pipeline.RunAsync(GenerateEvent(startDate.AddSeconds(20), sessionId: "ended-session"), organization, project);
        await RefreshDataAsync();

        // Assert
        var results = await _eventRepository.GetAllAsync(o => o.PageLimit(10));
        var firstSessionStart = results.Documents.Where(e => e.IsSessionStart()).OrderBy(e => e.Date).First();
        Assert.True(firstSessionStart.HasSessionEndTime());
        Assert.Equal(10m, firstSessionStart.Value);
    }

    [Theory]
    [InlineData(false)] // Only the start event that is missing from the read of all events cannot be read.
    [InlineData(true)]
    public async Task EventBatchProcessingAsync_StartEventsCannotBeRead_SavesOthersAndKeepsUnreadable(bool failAll)
    {
        // Arrange
        string[] sessionIds = ["ending-session", "unreadable-session"];
        var startDate = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(5));
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        await _pipeline.RunAsync(sessionIds.Select(id => GenerateEvent(startDate, sessionId: id)), organization, project);
        await RefreshDataAsync();

        var cacheClient = GetService<ICacheClient>();
        var cache = new ScopedCacheClient(cacheClient, "session");
        string[] cacheKeys = sessionIds.Select(id => $"{project.Id}:start:{id}").ToArray();
        string endingStartId = (await cache.GetAsync<string>(cacheKeys[0])).Value!;
        string unreadableStartId = (await cache.GetAsync<string>(cacheKeys[1])).Value!;
        await _eventRepository.RemoveAsync(unreadableStartId, o => o.ImmediateConsistency());
        using var handler = Assert.IsType<EventRepository>(_eventRepository).BeforeGet.AddHandler((_, args) =>
            failAll || args.Ids is [var id] && String.Equals(id.Value, unreadableStartId, StringComparison.Ordinal) ? throw new DocumentException("Elasticsearch is not available") : Task.CompletedTask);

        // Act
        await CreateSessionPlugin().EventBatchProcessingAsync(sessionIds
            .Select(id => new EventContext(GenerateEvent(startDate.AddSeconds(10), type: Event.KnownTypes.SessionEnd, sessionId: id), organization, project)).ToList());
        handler.Dispose();

        // Assert
        var endingStart = await _eventRepository.GetByIdAsync(endingStartId);
        Assert.NotNull(endingStart);
        Assert.Equal((!failAll, failAll ? 0m : 10m), (endingStart.HasSessionEndTime(), endingStart.Value));
        Assert.Equal([failAll, true], [await cache.ExistsAsync(cacheKeys[0]), await cache.ExistsAsync(cacheKeys[1])]);
    }

    private SessionPlugin CreateSessionPlugin(IEventRepository? eventRepository = null, AssignToStackAction? assignToStack = null)
    {
        var cacheClient = GetService<ICacheClient>();
        var updateStats = GetService<UpdateStatsAction>();
        var locationPlugin = GetService<LocationPlugin>();
        var options = GetService<AppOptions>();
        assignToStack ??= GetService<AssignToStackAction>();

        return new SessionPlugin(cacheClient, eventRepository ?? _eventRepository, assignToStack, updateStats, locationPlugin, _serializer, options, Log);
    }

    /// <summary>
    /// Saves session activity and then fails, like a bulk request that fails for another item.
    /// </summary>
    private class FailAfterUpdateProxy : DispatchProxy
    {
        public IEventRepository Inner { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            object? result = targetMethod!.Invoke(Inner, args);
            return String.Equals(targetMethod.Name, nameof(IEventRepository.UpdateSessionStartLastActivityAsync), StringComparison.Ordinal) ? FailAfterAsync((Task<IReadOnlySet<string>>)result!) : result;
        }

        private static async Task<IReadOnlySet<string>> FailAfterAsync(Task<IReadOnlySet<string>> update)
        {
            await update;
            throw new DocumentException("Some events could not be saved");
        }
    }

    /// <summary>
    /// Saves only some of several events that are added together (the first one by default), like a bulk request that fails for some of its items.
    /// </summary>
    private class PartialAddProxy : DispatchProxy
    {
        public IEventRepository Inner { get; set; } = null!;
        public Func<IEnumerable<PersistentEvent>, IEnumerable<PersistentEvent>> SelectSavedTogether { get; set; } = events => events.Take(1);
        public Func<PersistentEvent, bool> IsSaved { get; set; } = _ => true;
        public Exception SaveError { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (String.Equals(targetMethod!.Name, nameof(IEventRepository.AddAsync), StringComparison.Ordinal) && args![0] is IEnumerable<PersistentEvent> events)
                return AddSomeAsync(SelectSavedTogether(events).ToList());

            if (String.Equals(targetMethod.Name, nameof(IEventRepository.AddAsync), StringComparison.Ordinal) && args![0] is PersistentEvent ev && !IsSaved(ev))
                return Task.FromException<PersistentEvent>(SaveError);

            return targetMethod.Invoke(Inner, args);
        }

        private async Task AddSomeAsync(IReadOnlyCollection<PersistentEvent> events)
        {
            await Inner.AddAsync(events);
            throw new DocumentException("Some events could not be saved");
        }
    }

    [Fact]
    public async Task RunAsync_LateStartForExistingManualSession_CancelsStartAndUsesFirstEventDate()
    {
        // Arrange
        const string sessionId = "existing-session";
        var startDate = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(5));
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        await _pipeline.RunAsync(GenerateEvent(startDate, sessionId: sessionId), organization, project);
        await RefreshDataAsync();

        // Act
        var contexts = await _pipeline.RunAsync([
            GenerateEvent(startDate.AddSeconds(10), sessionId: sessionId),
            GenerateEvent(startDate.AddSeconds(25), type: Event.KnownTypes.Session, sessionId: sessionId)
        ], organization, project);
        await RefreshDataAsync();

        // Assert
        Assert.DoesNotContain(contexts, c => c.HasError);
        Assert.Equal([false, true], contexts.Select(c => c.IsCancelled));
        var results = await _eventRepository.GetAllAsync();
        Assert.Equal(3, results.Total);
        var sessionStart = Assert.Single(results.Documents, e => e.IsSessionStart());
        Assert.Equal(10, sessionStart.Value);
        Assert.False(sessionStart.HasSessionEndTime());
    }

    [Fact]
    public async Task EventBatchProcessingAsync_DuplicateManualSessionStarts_KeepsFirstStart()
    {
        // Arrange
        var startDate = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(5));
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var contexts = new[] { 0, 10, 20 }
            .Select(seconds => new EventContext(GenerateEvent(startDate.AddSeconds(seconds), type: Event.KnownTypes.Session, sessionId: "duplicate-start"), organization, project))
            .ToList();
        var sessionPlugin = GetService<SessionPlugin>();

        // Act
        await sessionPlugin.EventBatchProcessingAsync(contexts);

        // Assert
        Assert.Equal([false, true, true], contexts.Select(c => c.IsCancelled));
        Assert.Equal(20, contexts[0].Event.Value);
    }

    [Fact]
    public async Task CloseExistingAutoSessionAsync()
    {
        var firstEventDate = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(5));
        string identity = "blake@exceptionless.io";
        var events = new List<PersistentEvent> {
                GenerateEvent(firstEventDate, identity),
                GenerateEvent(firstEventDate.AddSeconds(10), identity, Event.KnownTypes.SessionHeartbeat)
            };

        var contexts = await _pipeline.RunAsync(events, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.DoesNotContain(contexts, c => c.HasError);
        Assert.Equal(1, contexts.Count(c => c is { IsCancelled: true, IsDiscarded: true }));
        Assert.Contains(contexts, c => c.IsProcessed);

        await RefreshDataAsync();
        var results = await _eventRepository.FindAsync(q => q.SortExpression(EventIndex.Alias.Date));
        Assert.Equal(2, results.Total);
        Assert.Equal(1, results.Documents.Count(e => e.IsSessionStart()));

        events =
        [
            GenerateEvent(firstEventDate.AddSeconds(10), identity, Event.KnownTypes.Session),
            GenerateEvent(firstEventDate.AddSeconds(20), identity, Event.KnownTypes.SessionEnd)
        ];

        await RefreshDataAsync();
        contexts = await _pipeline.RunAsync(events, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.DoesNotContain(contexts, c => c.HasError);
        Assert.Equal(1, contexts.Count(c => c.IsCancelled));
        Assert.Equal(1, contexts.Count(c => c.IsProcessed));

        await RefreshDataAsync();
        results = await _eventRepository.FindAsync(q => q.SortExpression(EventIndex.Alias.Date));
        Assert.Equal(3, results.Total);
        var sessionIds = results.Documents.Select(e => e.GetSessionId()).Distinct();
        Assert.Single(sessionIds);
        Assert.Equal(1, results.Documents.Count(e => e.IsSessionEnd()));

        var sessionStart = results.Documents.Single(e => e.IsSessionStart());
        Assert.Equal(20, sessionStart.Value);
        Assert.True(sessionStart.HasSessionEndTime());
    }

    [Fact]
    public async Task IgnoreDuplicateAutoEndSessionsAsync()
    {
        var firstEventDate = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(5));
        var events = new List<PersistentEvent> {
                GenerateEvent(firstEventDate, "blake@exceptionless.io", Event.KnownTypes.SessionEnd),
                GenerateEvent(firstEventDate.AddSeconds(10), "blake@exceptionless.io", Event.KnownTypes.SessionEnd)
            };

        var contexts = await _pipeline.RunAsync(events, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.DoesNotContain(contexts, c => c.HasError);
        Assert.Equal(2, contexts.Count(c => c.IsCancelled));
        Assert.False(contexts.All(c => c.IsProcessed));

        await RefreshDataAsync();
        var results = await _eventRepository.FindAsync(q => q.SortExpression(EventIndex.Alias.Date));
        Assert.Equal(0, results.Total);
    }

    [Fact]
    public async Task WillMarkAutoSessionHeartbeatStackHiddenAsync()
    {
        var firstEventDate = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(5));
        var events = new List<PersistentEvent> {
                GenerateEvent(firstEventDate.AddSeconds(10), "blake@exceptionless.io", Event.KnownTypes.SessionHeartbeat)
            };

        var contexts = await _pipeline.RunAsync(events, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.DoesNotContain(contexts, c => c.HasError);
        Assert.Equal(1, contexts.Count(c => c is { IsCancelled: true, IsDiscarded: true }));
        Assert.Equal(0, contexts.Count(c => c.IsProcessed));

        await RefreshDataAsync();
        var results = await _eventRepository.FindAsync(q => q.SortExpression(EventIndex.Alias.Date));
        Assert.Equal(1, results.Total);
        var sessionStart = results.Documents.FirstOrDefault(e => e.IsSessionStart());
        Assert.NotNull(sessionStart);

        var stack = await _stackRepository.GetByIdAsync(sessionStart.StackId);
        Assert.NotNull(stack);
        Assert.Equal(StackStatus.Ignored, stack.Status);
    }

    [Fact]
    public Task CreateManualSessionAsync()
    {
        return CreateManualSessionInternalAsync(DateTimeOffset.Now);
    }

    private async Task CreateManualSessionInternalAsync(DateTimeOffset start)
    {
        var ev = GenerateEvent(start, sessionId: "12345678");
        var context = await _pipeline.RunAsync(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.False(context.HasError, context.ErrorMessage);
        Assert.False(context.IsCancelled);
        Assert.True(context.IsProcessed);

        await RefreshDataAsync();
        var events = await _eventRepository.FindAsync(q => q.SortExpression(EventIndex.Alias.Date));
        Assert.Equal(2, events.Total);
        Assert.Single(events.Documents.Where(e => !String.IsNullOrEmpty(e.GetSessionId())).Select(e => e.GetSessionId()).Distinct());

        var sessionStartEvent = events.Documents.SingleOrDefault(e => e.IsSessionStart());
        Assert.NotNull(sessionStartEvent);
        Assert.Equal(0, sessionStartEvent.Value);
        Assert.False(sessionStartEvent.HasSessionEndTime());
    }

    [Fact]
    public async Task CanUpdateExistingManualSessionAsync()
    {
        var startDate = DateTimeOffset.Now.SubtractMinutes(5);
        await CreateManualSessionInternalAsync(startDate);

        var ev = GenerateEvent(startDate.AddMinutes(4), sessionId: "12345678");

        var context = await _pipeline.RunAsync(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.False(context.HasError, context.ErrorMessage);
        Assert.False(context.IsCancelled);
        Assert.True(context.IsProcessed);

        await RefreshDataAsync();
        var events = await _eventRepository.FindAsync(q => q.SortExpression(EventIndex.Alias.Date));
        Assert.Equal(3, events.Total);
        Assert.Single(events.Documents.Where(e => !String.IsNullOrEmpty(e.GetSessionId())).Select(e => e.GetSessionId()).Distinct());

        var sessionStart = events.Documents.First(e => e.IsSessionStart());
        Assert.Equal(240, sessionStart.Value);
        Assert.False(sessionStart.HasSessionEndTime());
    }

    [Fact]
    public async Task CreateManualSingleSessionStartEventAsync()
    {
        var firstEventDate = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(5));
        var events = new List<PersistentEvent> {
                GenerateEvent(firstEventDate, sessionId: "12345678"),
                GenerateEvent(firstEventDate.AddSeconds(10), type: Event.KnownTypes.Session, sessionId: "12345678"),
                GenerateEvent(firstEventDate.AddSeconds(20), type: Event.KnownTypes.SessionEnd, sessionId: "12345678"),
                GenerateEvent(firstEventDate.AddSeconds(30), sessionId: "12345678"),
            };

        var contexts = await _pipeline.RunAsync(events, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.DoesNotContain(contexts, c => c.HasError);
        Assert.DoesNotContain(contexts, c => c.IsCancelled);
        Assert.Contains(contexts, c => c.IsProcessed);

        await RefreshDataAsync();
        var results = await _eventRepository.FindAsync(q => q.SortExpression(EventIndex.Alias.Date));
        Assert.Equal(4, results.Total);
        Assert.Single(results.Documents.Where(e => !String.IsNullOrEmpty(e.GetSessionId())).Select(e => e.GetSessionId()).Distinct());

        var sessionStartEvent = results.Documents.SingleOrDefault(e => e.IsSessionStart());
        Assert.NotNull(sessionStartEvent);
        Assert.Equal(30, sessionStartEvent.Value);
        Assert.True(sessionStartEvent.HasSessionEndTime());
    }

    [Fact]
    public async Task CreateManualSessionStartEventAsync()
    {
        var firstEventDate = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(5));
        var events = new List<PersistentEvent> {
                GenerateEvent(firstEventDate, sessionId: "12345678"),
                // This event will be deduplicated as part of the manual session plugin.
                GenerateEvent(firstEventDate.AddSeconds(10), type: Event.KnownTypes.SessionEnd, sessionId: "12345678"),
                GenerateEvent(firstEventDate.AddSeconds(20), sessionId: "12345678"),
                GenerateEvent(firstEventDate.AddSeconds(30), type: Event.KnownTypes.SessionEnd, sessionId: "12345678"),
            };

        var contexts = await _pipeline.RunAsync(events, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.DoesNotContain(contexts, c => c.HasError);
        Assert.Equal(1, contexts.Count(c => c.IsCancelled));
        Assert.Equal(3, contexts.Count(c => c.IsProcessed));

        await RefreshDataAsync();
        var results = await _eventRepository.FindAsync(q => q.SortExpression(EventIndex.Alias.Date));
        Assert.Equal(4, results.Total);
        Assert.Equal(1, results.Documents.Count(e => e.IsSessionStart()));
        Assert.Equal(1, results.Documents.Count(e => e.IsSessionEnd()));

        var sessionStartEvent = results.Documents.First(e => e.IsSessionStart());
        Assert.NotNull(sessionStartEvent);
        Assert.Equal(30, sessionStartEvent.Value);
        Assert.True(sessionStartEvent.HasSessionEndTime());
    }

    [Fact]
    public async Task UpdateManualSessionLastActivityAsync()
    {
        var firstEventDate = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(5));
        var lastEventDate = firstEventDate.Add(TimeSpan.FromMinutes(1));

        var events = new List<PersistentEvent> {
                GenerateEvent(firstEventDate, type: Event.KnownTypes.Session, sessionId: "12345678"),
                GenerateEvent(firstEventDate.AddSeconds(10), sessionId: "12345678"),
                GenerateEvent(lastEventDate, type: Event.KnownTypes.SessionEnd, sessionId: "12345678")
            };

        var contexts = await _pipeline.RunAsync(events, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.DoesNotContain(contexts, c => c.HasError);
        Assert.DoesNotContain(contexts, c => c.IsCancelled);
        Assert.Contains(contexts, c => c.IsProcessed);

        await RefreshDataAsync();
        var results = await _eventRepository.FindAsync(q => q.SortExpression(EventIndex.Alias.Date));
        Assert.Equal(3, results.Total);
        Assert.Equal(1, results.Documents.Count(e => e.IsSessionStart()));
        Assert.Single(results.Documents.Where(e => !String.IsNullOrEmpty(e.GetSessionId())).Select(e => e.GetSessionId()).Distinct());
        Assert.Equal(1, results.Documents.Count(e => e.IsSessionEnd()));
        Assert.Equal((decimal)(lastEventDate - firstEventDate).TotalSeconds, results.Documents.First(e => e.IsSessionStart()).Value);
    }

    [Fact]
    public async Task CloseExistingManualSessionAsync()
    {
        var firstEventDate = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(5));
        var events = new List<PersistentEvent> {
                GenerateEvent(firstEventDate, sessionId: "12345678"),
                GenerateEvent(firstEventDate.AddSeconds(10), type: Event.KnownTypes.SessionHeartbeat, sessionId: "12345678")
            };

        var contexts = await _pipeline.RunAsync(events, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.DoesNotContain(contexts, c => c.HasError);
        Assert.Equal(1, contexts.Count(c => c is { IsCancelled: true, IsDiscarded: true }));
        Assert.Contains(contexts, c => c.IsProcessed);

        events =
        [
            GenerateEvent(firstEventDate.AddSeconds(10), type: Event.KnownTypes.Session, sessionId: "12345678"),
            GenerateEvent(firstEventDate.AddSeconds(20), type: Event.KnownTypes.SessionEnd, sessionId: "12345678")
        ];

        await RefreshDataAsync();
        contexts = await _pipeline.RunAsync(events, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.DoesNotContain(contexts, c => c.HasError);
        Assert.Equal(1, contexts.Count(c => c.IsCancelled));
        Assert.Contains(contexts, c => c.IsProcessed);

        await RefreshDataAsync();
        var results = await _eventRepository.FindAsync(q => q.SortExpression(EventIndex.Alias.Date));
        Assert.Equal(3, results.Total);
        Assert.Single(results.Documents.Where(e => !String.IsNullOrEmpty(e.GetSessionId())).Select(e => e.GetSessionId()).Distinct());
        Assert.Equal(1, results.Documents.Count(e => e.IsSessionEnd()));

        var sessionStarts = results.Documents.Where(e => e.IsSessionStart()).ToList();
        Assert.Single(sessionStarts);
        foreach (var sessionStart in sessionStarts)
        {
            Assert.Equal(20, sessionStart.Value);
            Assert.True(sessionStart.HasSessionEndTime());
        }
    }

    [Fact]
    public async Task IgnoreDuplicateManualEndSessionsAsync()
    {
        var firstEventDate = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(5));
        var events = new List<PersistentEvent> {
                GenerateEvent(firstEventDate, type: Event.KnownTypes.SessionEnd, sessionId: "12345678"),
                GenerateEvent(firstEventDate.AddSeconds(10), type: Event.KnownTypes.SessionEnd, sessionId: "12345678")
            };

        var contexts = await _pipeline.RunAsync(events, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.DoesNotContain(contexts, c => c.HasError);
        Assert.Equal(2, contexts.Count(c => c.IsCancelled));
        Assert.False(contexts.All(c => c.IsProcessed));

        await RefreshDataAsync();
        var results = await _eventRepository.FindAsync(q => q.SortExpression(EventIndex.Alias.Date));
        Assert.Equal(0, results.Total);
    }

    [Fact]
    public async Task WillMarkManualSessionHeartbeatStackHiddenAsync()
    {
        var firstEventDate = DateTimeOffset.Now.Subtract(TimeSpan.FromMinutes(5));
        var events = new List<PersistentEvent> {
                GenerateEvent(firstEventDate.AddSeconds(10), type: Event.KnownTypes.SessionHeartbeat, sessionId: "12345678")
            };

        var contexts = await _pipeline.RunAsync(events, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.DoesNotContain(contexts, c => c.HasError);
        Assert.Equal(1, contexts.Count(c => c is { IsCancelled: true, IsDiscarded: true }));
        Assert.Equal(0, contexts.Count(c => c.IsProcessed));

        await RefreshDataAsync();
        var results = await _eventRepository.FindAsync(q => q.SortExpression(EventIndex.Alias.Date));
        Assert.Equal(1, results.Total);
        var sessionStart = results.Documents.FirstOrDefault(e => e.IsSessionStart());
        Assert.NotNull(sessionStart);

        var stack = await _stackRepository.GetByIdAsync(sessionStart.StackId);
        Assert.NotNull(stack);
        Assert.Equal(StackStatus.Ignored, stack.Status);
    }

    [Fact]
    public void CanIndexExtendedData()
    {
        var ev = _eventData.GenerateEvent(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, generateTags: false, generateData: false, occurrenceDate: DateTime.UtcNow);
        ev.Data ??= new DataDictionary();
        ev.Data.Add("First Name", "Eric"); // invalid field name
        ev.Data.Add("IsVerified", true);
        ev.Data.Add("IsVerified1", true.ToString());
        ev.Data.Add("Age", Int32.MaxValue);
        ev.Data.Add("Age1", Int32.MaxValue.ToString(CultureInfo.InvariantCulture));
        ev.Data.Add("AgeDec", Decimal.MaxValue);
        ev.Data.Add("AgeDec1", Decimal.MaxValue.ToString(CultureInfo.InvariantCulture));
        ev.Data.Add("AgeDbl", Double.MaxValue);
        ev.Data.Add("AgeDbl1", Double.MaxValue.ToString("r", CultureInfo.InvariantCulture));
        ev.Data.Add(" Birthday ", DateTime.MinValue);
        ev.Data.Add("BirthdayWithOffset", DateTimeOffset.MinValue);
        ev.Data.Add("@excluded", DateTime.MinValue);
        ev.Data.Add("Address", new { State = "Texas" });
        ev.SetSessionId("123456789");

        ev.CopyDataToIndex([]);
        Assert.NotNull(ev.Idx);

        Assert.False(ev.Idx!.ContainsKey("first-name-s"));
        Assert.True(ev.Idx.ContainsKey("isverified-b"));
        Assert.True(ev.Idx.ContainsKey("isverified1-b"));
        Assert.True(ev.Idx.ContainsKey("age-n"));
        Assert.True(ev.Idx.ContainsKey("age1-n"));
        Assert.True(ev.Idx.ContainsKey("agedec-n"));
        Assert.True(ev.Idx.ContainsKey("agedec1-n"));
        Assert.True(ev.Idx.ContainsKey("agedbl-n"));
        Assert.True(ev.Idx.ContainsKey("agedbl1-n"));
        Assert.True(ev.Idx.ContainsKey("birthday-d"));
        Assert.True(ev.Idx.ContainsKey("birthdaywithoffset-d"));
        Assert.True(ev.Idx.ContainsKey("session-r"));
        Assert.Equal(11, ev.Idx.Count);
    }

    [Fact]
    public async Task SyncStackTagsAsync()
    {
        const string Tag1 = "Tag One";
        const string Tag2 = "Tag Two";
        const string Tag2_Lowercase = "tag two";

        var ev = GenerateEvent(DateTime.UtcNow);
        ev.Tags ??= [];
        ev.Tags.Add(Tag1);

        var context = await _pipeline.RunAsync(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.False(context.HasError, context.ErrorMessage);

        ev = await _eventRepository.GetByIdAsync(ev.Id);
        Assert.NotNull(ev);
        Assert.NotNull(ev.StackId);

        var stack = await _stackRepository.GetByIdAsync(ev.StackId, o => o.Cache());
        Assert.NotNull(stack);
        Assert.Equal(new[] { Tag1 }, stack.Tags.ToArray());

        ev = _eventData.GenerateEvent(stackId: ev.StackId, projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, generateTags: false, occurrenceDate: DateTime.UtcNow);
        ev.Tags ??= [];
        ev.Tags.Add(Tag2);

        await RefreshDataAsync();
        context = await _pipeline.RunAsync(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.False(context.HasError, context.ErrorMessage);
        stack = await _stackRepository.GetByIdAsync(ev.StackId, o => o.Cache());
        Assert.NotNull(stack);
        Assert.Equal(new[] { Tag1, Tag2 }, stack.Tags.ToArray());

        ev = _eventData.GenerateEvent(stackId: ev.StackId, projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, generateTags: false, occurrenceDate: DateTime.UtcNow);
        ev.Tags ??= [];
        ev.Tags.Add(Tag2_Lowercase);

        await RefreshDataAsync();
        context = await _pipeline.RunAsync(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.False(context.HasError, context.ErrorMessage);
        stack = await _stackRepository.GetByIdAsync(ev.StackId, o => o.Cache());
        Assert.NotNull(stack);
        Assert.Equal(new[] { Tag1, Tag2 }, stack.Tags.ToArray());
    }

    [Fact]
    public async Task RemoveTagsExceedingLimitsWhileKeepingKnownTags()
    {
        string LargeRemovedTags = new('x', 150);

        var ev = GenerateEvent(DateTime.UtcNow);
        ev.Tags ??= [];
        ev.Tags.Add(LargeRemovedTags);

        var context = await _pipeline.RunAsync(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.False(context.HasError, context.ErrorMessage);

        ev = await _eventRepository.GetByIdAsync(ev.Id);
        Assert.NotNull(ev);
        Assert.NotNull(ev.StackId);
        Assert.NotNull(ev.Tags);
        Assert.Empty(ev.Tags);

        var stack = await _stackRepository.GetByIdAsync(ev.StackId, o => o.Cache());
        Assert.NotNull(stack);
        Assert.Empty(stack.Tags);

        ev = _eventData.GenerateEvent(stackId: ev.StackId, projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, generateTags: false, occurrenceDate: DateTime.UtcNow);
        ev.Tags ??= [];
        ev.Tags.AddRange(Enumerable.Range(0, 100).Select(i => i.ToString()));

        await RefreshDataAsync();
        context = await _pipeline.RunAsync(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.False(context.HasError, context.ErrorMessage);

        ev = await _eventRepository.GetByIdAsync(ev.Id);
        Assert.NotNull(ev);
        Assert.NotNull(ev.StackId);
        Assert.NotNull(ev.Tags);
        Assert.Equal(50, ev.Tags.Count);

        stack = await _stackRepository.GetByIdAsync(ev.StackId, o => o.Cache());
        Assert.NotNull(stack);
        Assert.Equal(50, stack.Tags.Count);

        ev = _eventData.GenerateEvent(stackId: ev.StackId, projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, generateTags: false, occurrenceDate: DateTime.UtcNow);
        ev.Tags ??= [];
        ev.Tags.Add(new string('x', 150));
        ev.Tags.AddRange(Enumerable.Range(100, 200).Select(i => i.ToString()));
        ev.Tags.Add(Event.KnownTags.Critical);

        await RefreshDataAsync();
        context = await _pipeline.RunAsync(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.False(context.HasError, context.ErrorMessage);

        ev = await _eventRepository.GetByIdAsync(ev.Id);
        Assert.NotNull(ev);
        Assert.NotNull(ev.StackId);
        Assert.NotNull(ev.Tags);
        Assert.Equal(50, ev.Tags.Count);
        Assert.DoesNotContain(new string('x', 150), ev.Tags);
        Assert.Contains(Event.KnownTags.Critical, ev.Tags);

        stack = await _stackRepository.GetByIdAsync(ev.StackId, o => o.Cache());
        Assert.NotNull(stack);
        Assert.Equal(50, stack.Tags.Count);
        Assert.DoesNotContain(new string('x', 150), stack.Tags);
        Assert.Contains(Event.KnownTags.Critical, stack.Tags);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task RunAsync_NewStackBatch_AssignsAndReusesDistinctStackIds(int stackCount)
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var utcNow = TimeProvider.GetUtcNow();
        var contexts = new List<EventContext>();
        for (int i = 0; i < stackCount; i++)
        {
            string source = Guid.NewGuid().ToString();
            contexts.AddRange(Enumerable.Range(0, 2).Select(_ => new EventContext(
                _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, occurrenceDate: utcNow, generateTags: false, generateData: false, type: Event.KnownTypes.Log, source: source), organization, project)));
        }

        // Act
        await _pipeline.RunAsync(contexts);

        // Assert
        Assert.All(contexts, context => Assert.False(context.HasError, context.ErrorMessage));
        Assert.All(contexts, context => Assert.True(context.IsProcessed));
        Assert.All(contexts, context => Assert.False(String.IsNullOrEmpty(context.Stack?.Id)));
        Assert.Equal(stackCount, contexts.Select(context => context.Stack!.Id).Distinct().Count());
        Assert.Equal(stackCount, contexts.Count(context => context.IsNew));
        Assert.Equal(stackCount, contexts.Count(context => !context.IsNew));
        Assert.All(contexts, context => Assert.False(context.IsRegression));
        foreach (var stackContexts in contexts.GroupBy(context => context.Event.Source))
        {
            Assert.Same(stackContexts.First().Stack, stackContexts.Last().Stack);
            Assert.Equal(2, stackContexts.First().Stack!.TotalOccurrences);
        }
    }

    [Fact]
    public async Task RunAsync_KnownAndNewStacksInOneBatch_AssignsEveryEventToItsStack()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var utcNow = TimeProvider.GetUtcNow();
        PersistentEvent CreateEvent(string source, string? stackId = null) => _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, stackId: stackId, occurrenceDate: utcNow, generateTags: false, generateData: false, type: Event.KnownTypes.Log, source: source);

        var known = await _pipeline.RunAsync(Enumerable.Range(0, 12).Select(i => CreateEvent($"known-{i}")).ToList(), organization, project);
        var knownStackIds = known.ToDictionary(c => c.Event.Source!, c => c.Event.StackId);
        await RefreshDataAsync();
        await GetService<ICacheClient>().RemoveAllAsync();
        await _pipeline.RunAsync([CreateEvent("known-0"), CreateEvent("known-1")], organization, project);

        var events = new List<PersistentEvent> { CreateEvent("unrelated", knownStackIds["known-2"]) };
        events.AddRange(Enumerable.Range(0, 24).SelectMany(i => new[] { CreateEvent($"known-{i % 12}"), CreateEvent($"new-{i}"), CreateEvent($"new-{i}") }));

        // Act
        var contexts = await _pipeline.RunAsync(events, organization, project);
        await RefreshDataAsync();

        // Assert
        Assert.All(contexts, c => Assert.False(c.HasError, c.ErrorMessage));
        Assert.Equal(knownStackIds["known-2"], contexts.First().Event.StackId);
        Assert.All(contexts.Skip(1).Where(c => c.Event.Source!.StartsWith("known-", StringComparison.Ordinal)), c => Assert.Equal((knownStackIds[c.Event.Source!], false), (c.Event.StackId, c.IsNew)));

        var newStacks = contexts.Where(c => c.Event.Source!.StartsWith("new-", StringComparison.Ordinal)).GroupBy(c => c.Event.Source).ToList();
        Assert.Equal(24, newStacks.Count);
        Assert.All(newStacks, g => Assert.Same(g.First().Stack, g.Last().Stack));
        Assert.All(newStacks, g => Assert.Equal([true, false], g.Select(c => c.IsNew)));
        Assert.Equal(36, (await _stackRepository.CountAsync()).Total);
    }

    [Fact]
    public async Task RunAsync_UnreadableCachedStack_FindsStackInElasticsearch()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        PersistentEvent CreateEvent(string source) => _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, occurrenceDate: TimeProvider.GetUtcNow(), generateTags: false, generateData: false, type: Event.KnownTypes.Log, source: source);
        var knownContexts = await _pipeline.RunAsync([CreateEvent("unreadable"), CreateEvent("readable")], organization, project);
        await RefreshDataAsync();

        var cache = GetService<ICacheClient>();
        string[] stackCacheKeys = ((InMemoryCacheClient)cache).Keys.Where(k => k.Contains(knownContexts.First().Stack!.SignatureHash, StringComparison.Ordinal)).ToArray();
        foreach (string cacheKey in stackCacheKeys)
            await cache.SetAsync(cacheKey, "not a stack");

        // Act
        var contexts = await _pipeline.RunAsync([CreateEvent("unreadable"), CreateEvent("readable")], organization, project);

        // Assert
        Assert.NotEmpty(stackCacheKeys);
        Assert.All(contexts, c => Assert.False(c.HasError, c.ErrorMessage));
        Assert.Equal(knownContexts.Select(c => c.Event.StackId), contexts.Select(c => c.Event.StackId));
    }

    [Fact]
    public async Task RunAsync_OneStackCannotBeCreated_OnlyFailsThatEvent()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        PersistentEvent CreateEvent(string type, string source) => _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, occurrenceDate: TimeProvider.GetUtcNow(), generateTags: false, generateData: false, type: type, source: source);

        // Act
        var contexts = await _pipeline.RunAsync([
            CreateEvent(Event.KnownTypes.Log, "first"),
            CreateEvent(new string('a', 101), "invalid"),
            CreateEvent(Event.KnownTypes.Log, "last")
        ], organization, project);
        await RefreshDataAsync();

        // Assert
        Assert.Equal([false, true, false], contexts.Select(c => c.HasError));
        Assert.Equal([true, false, true], contexts.Select(c => c.IsProcessed && c.IsNew));
        Assert.Equal(2, (await _stackRepository.CountAsync()).Total);
        Assert.Equal(2, (await _eventRepository.CountAsync()).Total);
    }

    [Fact]
    public async Task ProcessBatchAsync_StackIsLocked_WaitsOnceForAllItsEvents()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var lockProvider = new Mock<ILockProvider>();
        var action = ActivatorUtilities.CreateInstance<AssignToStackAction>(GetService<IServiceProvider>(), lockProvider.Object);
        var contexts = Enumerable.Range(0, 3)
            .Select(_ => _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, occurrenceDate: TimeProvider.GetUtcNow(), generateTags: false, generateData: false, type: Event.KnownTypes.Log, source: "locked"))
            .Select(ev => new EventContext(ev, organization, project))
            .ToList();

        // Act
        await action.ProcessBatchAsync(contexts);

        // Assert
        Assert.All(contexts, c => Assert.StartsWith("Unable to create new stack", c.ErrorMessage, StringComparison.Ordinal));
        lockProvider.Verify(p => p.TryAcquireAsync(It.IsAny<string>(), It.IsAny<TimeSpan?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ProcessBatchAsync_StacksCannotBeSaved_StopsCreatingStacks()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        int attempts = 0;
        var repository = new Mock<IStackRepository>();
        repository.Setup(r => r.GetStacksBySignatureHashAsync(project.Id, It.IsAny<IReadOnlyCollection<string>>())).ReturnsAsync(new Dictionary<string, Stack>());
        repository.Setup(r => r.AddAsync(It.IsAny<Stack>(), It.IsAny<CommandOptionsDescriptor<Stack>>())).Returns(async () =>
        {
            Interlocked.Increment(ref attempts);
            await Task.Yield();
            throw new DocumentException("Elasticsearch is not available");
        });
        var action = ActivatorUtilities.CreateInstance<AssignToStackAction>(GetService<IServiceProvider>(), repository.Object);
        var contexts = Enumerable.Range(0, 40)
            .Select(i => _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, occurrenceDate: TimeProvider.GetUtcNow(), generateTags: false, generateData: false, type: Event.KnownTypes.Log, source: $"source-{i}"))
            .Select(ev => new EventContext(ev, organization, project))
            .ToList();

        // Act
        await action.ProcessBatchAsync(contexts);

        // Assert
        Assert.All(contexts, c => Assert.IsType<DocumentException>(c.Exception));
        Assert.InRange(attempts, 1, 20);
    }

    [Fact]
    public async Task RunAsync_ConcurrentBatchesWithSameNewStacks_CreatesOneStackPerSignature()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var utcNow = TimeProvider.GetUtcNow();
        var batches = Enumerable.Range(0, 4).Select(batch => Enumerable.Range(0, 15)
            .Select(i => _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, occurrenceDate: utcNow, generateTags: false, generateData: false, type: Event.KnownTypes.Log, source: $"source-{(i + batch * 4) % 15}"))
            .ToList()).ToList();

        // Act
        var results = await Task.WhenAll(batches.Select(events => _pipeline.RunAsync(events, organization, project)));
        await RefreshDataAsync();

        // Assert
        var contexts = results.SelectMany(r => r).ToList();
        Assert.All(contexts, c => Assert.False(c.HasError, c.ErrorMessage));
        Assert.Equal(15, contexts.Count(c => c.IsNew));
        Assert.All(contexts.GroupBy(c => c.Event.Source), g => Assert.Single(g.Select(c => c.Event.StackId).Distinct(StringComparer.Ordinal)));
        Assert.Equal(15, (await _stackRepository.CountAsync()).Total);
    }

    [Fact]
    public async Task EnsureSingleGlobalErrorStackAsync()
    {
        var contexts = new List<EventContext> {
                new(new PersistentEvent {
                    ProjectId = TestConstants.ProjectId,
                    OrganizationId = TestConstants.OrganizationId,
                    Message = "Test Exception",
                    Date = DateTime.UtcNow,
                    Type = Event.KnownTypes.Error,
                    Data = new DataDictionary { { "@error", new Error { Message = "Test Exception", Type = "Error" } } }
                }, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject()),
                new(new PersistentEvent {
                    ProjectId = TestConstants.ProjectId,
                    OrganizationId = TestConstants.OrganizationId,
                    Message = "Test Exception",
                    Date = DateTime.UtcNow,
                    Type = Event.KnownTypes.Error,
                    Data = new DataDictionary { { "@error", new Error { Message = "Test Exception 2", Type = "Error" } } }
                }, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject()),
            };

        await _pipeline.RunAsync(contexts);
        Assert.True(contexts.All(c => !c.HasError));
        Assert.True(contexts.All(c => c.Stack?.Id == contexts.First().Stack?.Id));
        Assert.Equal(1, contexts.Count(c => c.IsNew));
        Assert.Equal(1, contexts.Count(c => !c.IsNew));
        Assert.Equal(2, contexts.Count(c => !c.IsRegression));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task RunAsync_ExistingStackBatch_AggregatesTagsAndOccurrenceCounts(bool firstUsesExplicitStackId, bool secondUsesExplicitStackId)
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var source = Guid.NewGuid().ToString();
        var utcNow = TimeProvider.GetUtcNow();
        var initialEvent = _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, occurrenceDate: utcNow.AddMinutes(-3), generateTags: false, generateData: false, type: Event.KnownTypes.Log, source: source);
        var initialContext = await _pipeline.RunAsync(initialEvent, organization, project);
        var stackId = initialContext.Stack!.Id;
        await RefreshDataAsync();

        var firstEvent = _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, stackId: firstUsesExplicitStackId ? stackId : null, occurrenceDate: utcNow.AddMinutes(-2), generateTags: false, generateData: false, type: Event.KnownTypes.Log, source: source);
        firstEvent.Tags = new TagSet { "first-tag" };
        var secondEvent = _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, stackId: secondUsesExplicitStackId ? stackId : null, occurrenceDate: utcNow.AddMinutes(-1), generateTags: false, generateData: false, type: Event.KnownTypes.Log, source: source);
        secondEvent.Tags = new TagSet { "second-tag" };

        // Act
        var contexts = await _pipeline.RunAsync([firstEvent, secondEvent], organization, project);
        await RefreshDataAsync();

        // Assert
        Assert.All(contexts, context => Assert.False(context.HasError, context.ErrorMessage));
        Assert.All(contexts, context => Assert.True(context.IsProcessed));
        Assert.Same(contexts.First().Stack, contexts.Last().Stack);
        Assert.Equal(3, contexts.First().Stack!.TotalOccurrences);

        var savedStack = await _stackRepository.GetByIdAsync(stackId, o => o.Cache());
        Assert.NotNull(savedStack);
        Assert.Equal(new[] { "first-tag", "second-tag" }, savedStack.Tags.Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task ProcessBatchAsync_StackFoundInsideCreationLock_ReusesStackForRemainingEvents()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var source = Guid.NewGuid().ToString();
        var signatureHash = new[] { Event.KnownTypes.Log, source }.ToSHA1();
        var stackData = GetService<StackData>();
        var stack = stackData.GenerateStack(generateId: true, organizationId: organization.Id, projectId: project.Id, type: Event.KnownTypes.Log, signatureHash: signatureHash);
        stack.Tags.Clear();
        await _stackRepository.AddAsync(stack, o => o.ImmediateConsistency().Cache());

        int signatureReads = 0;
        var repository = new Mock<IStackRepository>(MockBehavior.Strict);
        repository.Setup(r => r.GetStacksBySignatureHashAsync(project.Id, It.IsAny<IReadOnlyCollection<string>>())).Returns(() =>
        {
            signatureReads++;
            return Task.FromResult<IReadOnlyDictionary<string, Stack>>(new Dictionary<string, Stack>());
        });
        repository.Setup(r => r.GetStackBySignatureHashAsync(project.Id, signatureHash)).Returns(() =>
        {
            signatureReads++;
            return _stackRepository.GetByIdAsync(stack.Id, o => o.Cache());
        });
        repository.Setup(r => r.UpdateTagsAsync(It.IsAny<Stack>())).Returns((Stack updated) => _stackRepository.UpdateTagsAsync(updated));

        var formatting = GetService<FormattingPluginManager>();
        var publisher = GetService<IMessagePublisher>();
        var options = GetService<AppOptions>();
        var lockProvider = GetService<ILockProvider>();
        var action = new AssignToStackAction(repository.Object, formatting, publisher, options, lockProvider, Log);
        var utcNow = TimeProvider.GetUtcNow();
        var firstEvent = _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, occurrenceDate: utcNow, generateTags: false, generateData: false, type: Event.KnownTypes.Log, source: source);
        var secondEvent = _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, occurrenceDate: utcNow, generateTags: false, generateData: false, type: Event.KnownTypes.Log, source: source);
        secondEvent.Tags = new TagSet { "second-tag" };
        var contexts = new[] { new EventContext(firstEvent, organization, project), new EventContext(secondEvent, organization, project) };

        // Act
        await action.ProcessBatchAsync(contexts);

        // Assert
        Assert.All(contexts, context => Assert.False(context.HasError, context.ErrorMessage));
        Assert.All(contexts, context => Assert.False(context.IsNew));
        Assert.All(contexts, context => Assert.Equal(stack.Id, context.Event.StackId));
        Assert.Same(contexts[0].Stack, contexts[1].Stack);
        Assert.Equal(2, signatureReads);
        var savedStack = await _stackRepository.GetByIdAsync(stack.Id, o => o.Cache());
        Assert.Contains("second-tag", savedStack!.Tags);
    }

    [Fact]
    public async Task RunAsync_NewStackGetsTagBeforeItIsSearchable_KeepsOneStack()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        PersistentEvent CreateEvent(string tag) => new() { Type = Event.KnownTypes.Log, Source = "shared", Date = TimeProvider.GetUtcNow(), Tags = [tag] };

        // Act
        var created = await _pipeline.RunAsync(CreateEvent("first"), organization, project);
        var tagged = await _pipeline.RunAsync(CreateEvent("second"), organization, project);
        var last = await _pipeline.RunAsync(CreateEvent("second"), organization, project);

        // Assert
        Assert.Equal([created.Event.StackId, created.Event.StackId], [tagged.Event.StackId, last.Event.StackId]);
        Assert.False(last.IsNew);
    }

    [Fact]
    public async Task RunAsync_DifferentStackIdsWithSameSignature_PreservesBothStacks()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var stackData = GetService<StackData>();
        var signatureHash = Guid.NewGuid().ToString("N");
        var firstStack = stackData.GenerateStack(generateId: true, organizationId: organization.Id, projectId: project.Id, type: Event.KnownTypes.Log, signatureHash: signatureHash);
        var secondStack = stackData.GenerateStack(generateId: true, organizationId: organization.Id, projectId: project.Id, type: Event.KnownTypes.Log, signatureHash: signatureHash);
        firstStack.Tags.Clear();
        secondStack.Tags.Clear();
        await _stackRepository.AddAsync(firstStack, o => o.ImmediateConsistency().Cache());
        await _stackRepository.AddAsync(secondStack, o => o.ImmediateConsistency().Cache());

        var utcNow = TimeProvider.GetUtcNow();
        var firstEvent = _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, stackId: firstStack.Id, occurrenceDate: utcNow.AddMinutes(-2), generateTags: false, generateData: false, type: Event.KnownTypes.Log);
        firstEvent.Tags = new TagSet { "first-tag" };
        var secondEvent = _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, stackId: secondStack.Id, occurrenceDate: utcNow.AddMinutes(-1), generateTags: false, generateData: false, type: Event.KnownTypes.Log);
        secondEvent.Tags = new TagSet { "second-tag" };
        await RefreshDataAsync();

        // Act
        var contexts = await _pipeline.RunAsync([firstEvent, secondEvent], organization, project);
        await RefreshDataAsync();

        // Assert
        Assert.All(contexts, context => Assert.False(context.HasError, context.ErrorMessage));
        Assert.All(contexts, context => Assert.True(context.IsProcessed));
        Assert.NotSame(contexts.First().Stack, contexts.Last().Stack);
        Assert.Equal(firstStack.Id, contexts.First().Event.StackId);
        Assert.Equal(secondStack.Id, contexts.Last().Event.StackId);

        var savedFirstStack = await _stackRepository.GetByIdAsync(firstStack.Id, o => o.Cache());
        var savedSecondStack = await _stackRepository.GetByIdAsync(secondStack.Id, o => o.Cache());
        Assert.Contains("first-tag", savedFirstStack!.Tags);
        Assert.Contains("second-tag", savedSecondStack!.Tags);
    }

    [Fact]
    public async Task ProcessBatchAsync_StackIsLocked_OnlyFailsThatEvent()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var innerLockProvider = GetService<ILockProvider>();
        string lockedStack = $"new-stack:{project.Id}:{new[] { Event.KnownTypes.Log, "locked" }.ToSHA1()}";
        var lockProvider = new Mock<ILockProvider>();
        lockProvider.Setup(p => p.TryAcquireAsync(It.IsAny<string>(), It.IsAny<TimeSpan?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns<string, TimeSpan?, bool, CancellationToken>((resource, expires, releaseOnDispose, cancellationToken) => String.Equals(resource, lockedStack, StringComparison.Ordinal)
                ? Task.FromResult<ILock?>(null)
                : innerLockProvider.TryAcquireAsync(resource, expires, releaseOnDispose, cancellationToken));
        var action = ActivatorUtilities.CreateInstance<AssignToStackAction>(GetService<IServiceProvider>(), lockProvider.Object);
        var contexts = new[] { "locked", "valid" }
            .Select(source => _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, occurrenceDate: TimeProvider.GetUtcNow(), generateTags: false, generateData: false, type: Event.KnownTypes.Log, source: source))
            .Select(ev => new EventContext(ev, organization, project))
            .ToList();

        // Act
        await action.ProcessBatchAsync(contexts);

        // Assert
        Assert.Equal([true, false], contexts.Select(c => c.HasError));
        Assert.Equal([false, true], contexts.Select(c => !String.IsNullOrEmpty(c.Event.StackId)));
    }

    [Fact]
    public async Task RunAsync_UnknownStackIdInBatch_OnlyFailsThatEvent()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var utcNow = TimeProvider.GetUtcNow();
        PersistentEvent CreateEvent(string? stackId = null) => _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, stackId: stackId, occurrenceDate: utcNow, generateTags: false, generateData: false, type: Event.KnownTypes.Log, source: "valid");

        // Act
        var contexts = await _pipeline.RunAsync([CreateEvent(), CreateEvent(TestConstants.StackId), CreateEvent()], organization, project);
        await RefreshDataAsync();

        // Assert
        Assert.Equal([false, true, false], contexts.Select(c => c.HasError));
        Assert.Equal("Invalid StackId.", contexts.ElementAt(1).ErrorMessage);
        Assert.Equal(2, (await _eventRepository.CountAsync()).Total);
    }

    [Fact]
    public async Task EnsureSingleRegressionAsync()
    {
        var utcNow = DateTime.UtcNow;
        var ev = _eventData.GenerateEvent(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, occurrenceDate: utcNow);
        var context = new EventContext(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        await _pipeline.RunAsync(context);

        Assert.False(context.HasError, context.ErrorMessage);
        Assert.True(context.IsProcessed);
        Assert.False(context.IsRegression);

        ev = await _eventRepository.GetByIdAsync(ev.Id);
        Assert.NotNull(ev);

        var stack = await _stackRepository.GetByIdAsync(ev.StackId);
        Assert.NotNull(stack);
        stack.MarkFixed(null, TimeProvider);
        await _stackRepository.SaveAsync(stack, o => o.Cache());

        var contexts = new List<EventContext> {
                new(_eventData.GenerateEvent(stackId: ev.StackId, projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, occurrenceDate: utcNow.AddMinutes(-1)), _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject()),
                new(_eventData.GenerateEvent(stackId: ev.StackId, projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, occurrenceDate: utcNow.AddMinutes(-1)), _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject())
            };

        await RefreshDataAsync();
        await _pipeline.RunAsync(contexts);
        Assert.True(contexts.All(c => !c.HasError));
        Assert.Equal(0, contexts.Count(c => c.IsRegression));
        Assert.Equal(2, contexts.Count(c => !c.IsRegression));

        contexts =
        [
            new(
                _eventData.GenerateEvent(stackId: ev.StackId, projectId: TestConstants.ProjectId,
                    organizationId: TestConstants.OrganizationId, occurrenceDate: utcNow.AddMinutes(1)),
                _organizationData.GenerateSampleOrganization(_billingManager, _plans),
                _projectData.GenerateSampleProject()),
            new(
                _eventData.GenerateEvent(stackId: ev.StackId, projectId: TestConstants.ProjectId,
                    organizationId: TestConstants.OrganizationId, occurrenceDate: utcNow.AddMinutes(1)),
                _organizationData.GenerateSampleOrganization(_billingManager, _plans),
                _projectData.GenerateSampleProject())
        ];

        await RefreshDataAsync();
        await _pipeline.RunAsync(contexts);
        Assert.True(contexts.All(c => !c.HasError));
        Assert.Equal(1, contexts.Count(c => c.IsRegression));
        Assert.Equal(1, contexts.Count(c => !c.IsRegression));

        contexts =
        [
            new(
                _eventData.GenerateEvent(stackId: ev.StackId, projectId: TestConstants.ProjectId,
                    organizationId: TestConstants.OrganizationId, occurrenceDate: utcNow.AddMinutes(1)),
                _organizationData.GenerateSampleOrganization(_billingManager, _plans),
                _projectData.GenerateSampleProject()),
            new(
                _eventData.GenerateEvent(stackId: ev.StackId, projectId: TestConstants.ProjectId,
                    organizationId: TestConstants.OrganizationId, occurrenceDate: utcNow.AddMinutes(1)),
                _organizationData.GenerateSampleOrganization(_billingManager, _plans),
                _projectData.GenerateSampleProject())
        ];

        await RefreshDataAsync();
        await _pipeline.RunAsync(contexts);
        Assert.True(contexts.All(c => !c.HasError));
        Assert.Equal(2, contexts.Count(c => !c.IsRegression));
    }

    [Fact]
    public async Task ProcessBatchAsync_StackWithoutRegression_ContinuesProcessingRemainingStacks()
    {
        // Arrange
        var fixedAtUtc = new DateTimeOffset(2026, 8, 27, 12, 0, 0, TimeSpan.Zero);
        TimeProvider.SetUtcNow(fixedAtUtc);

        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var firstContext = await _pipeline.RunAsync(
            _eventData.GenerateEvent(projectId: project.Id, organizationId: organization.Id, source: "first-stack", type: Event.KnownTypes.Log, occurrenceDate: fixedAtUtc.AddMinutes(-2)),
            organization,
            project);
        var secondContext = await _pipeline.RunAsync(
            _eventData.GenerateEvent(projectId: project.Id, organizationId: organization.Id, source: "second-stack", type: Event.KnownTypes.Log, occurrenceDate: fixedAtUtc.AddMinutes(-2)),
            organization,
            project);

        Assert.NotNull(firstContext.Stack);
        Assert.NotNull(secondContext.Stack);
        Assert.NotEqual(firstContext.Stack.Id, secondContext.Stack.Id);
        firstContext.Stack.MarkFixed(null, TimeProvider);
        secondContext.Stack.MarkFixed(null, TimeProvider);
        Assert.Equal(fixedAtUtc.UtcDateTime, firstContext.Stack.DateFixed);
        Assert.Equal(fixedAtUtc.UtcDateTime, secondContext.Stack.DateFixed);

        await _stackRepository.SaveAsync(firstContext.Stack, o => o.ImmediateConsistency().Cache());
        await _stackRepository.SaveAsync(secondContext.Stack, o => o.ImmediateConsistency().Cache());
        await RefreshDataAsync();
        TimeProvider.Advance(TimeSpan.FromMinutes(2));

        var contexts = new List<EventContext>
        {
            new(_eventData.GenerateEvent(stackId: firstContext.Stack.Id, projectId: project.Id, organizationId: organization.Id, source: "first-stack", type: Event.KnownTypes.Log, occurrenceDate: fixedAtUtc.AddMinutes(-1)), organization, project),
            new(_eventData.GenerateEvent(stackId: secondContext.Stack.Id, projectId: project.Id, organizationId: organization.Id, source: "second-stack", type: Event.KnownTypes.Log, occurrenceDate: fixedAtUtc.AddMinutes(1)), organization, project)
        };

        // Act
        await _pipeline.RunAsync(contexts);

        // Assert
        Assert.False(contexts[0].IsRegression);
        Assert.Equal(StackStatus.Fixed, contexts[0].Stack?.Status);
        Assert.True(contexts[1].IsRegression);
        Assert.Equal(StackStatus.Regressed, contexts[1].Stack?.Status);
    }

    [Fact]
    public async Task EnsureVersionedRegressionAsync()
    {
        var utcNow = DateTime.UtcNow;
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var ev = _eventData.GenerateEvent(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, occurrenceDate: utcNow);
        var context = new EventContext(ev, organization, project);
        await _pipeline.RunAsync(context);
        await RefreshDataAsync();

        Assert.False(context.HasError, context.ErrorMessage);
        Assert.True(context.IsProcessed);
        Assert.False(context.IsRegression);

        ev = await _eventRepository.GetByIdAsync(ev.Id);
        Assert.NotNull(ev);

        var stack = await _stackRepository.GetByIdAsync(ev.StackId);
        Assert.NotNull(stack);
        stack.MarkFixed(new SemanticVersion(1, 0, 1, ["rc2"]), TimeProvider);
        await _stackRepository.SaveAsync(stack, o => o.Cache());

        var contexts = new List<EventContext> {
                new(_eventData.GenerateEvent(stackId: ev.StackId, projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, occurrenceDate: utcNow.AddMinutes(1)), organization, project),
                new(_eventData.GenerateEvent(stackId: ev.StackId, projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, occurrenceDate: utcNow.AddMinutes(1), semver: "1.0.0"), organization, project),
                new(_eventData.GenerateEvent(stackId: ev.StackId, projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, occurrenceDate: utcNow.AddMinutes(1), semver: "1.0.0-beta2"), organization, project)
            };

        await RefreshDataAsync();
        await _pipeline.RunAsync(contexts);
        Assert.True(contexts.All(c => !c.HasError));
        Assert.Equal(0, contexts.Count(c => c.IsRegression));
        Assert.Equal(3, contexts.Count(c => !c.IsRegression));

        contexts =
        [
            new(
                _eventData.GenerateEvent(stackId: ev.StackId, projectId: TestConstants.ProjectId,
                    organizationId: TestConstants.OrganizationId, occurrenceDate: utcNow.AddMinutes(1),
                    semver: "1.0.0"), organization, project),
            new(
                _eventData.GenerateEvent(stackId: ev.StackId, projectId: TestConstants.ProjectId,
                    organizationId: TestConstants.OrganizationId, occurrenceDate: utcNow.AddMinutes(1),
                    semver: "1.0.1-rc1"), organization, project),
            new(
                _eventData.GenerateEvent(stackId: ev.StackId, projectId: TestConstants.ProjectId,
                    organizationId: TestConstants.OrganizationId, occurrenceDate: utcNow.AddMinutes(1),
                    semver: "1.0.1-rc3"), organization, project),
            new(
                _eventData.GenerateEvent(stackId: ev.StackId, projectId: TestConstants.ProjectId,
                    organizationId: TestConstants.OrganizationId, occurrenceDate: utcNow.AddMinutes(-1),
                    semver: "1.0.1-rc3"), organization, project)
        ];

        await RefreshDataAsync();
        await _pipeline.RunAsync(contexts);
        Assert.True(contexts.All(c => !c.HasError));
        Assert.Equal(1, contexts.Count(c => c.IsRegression));
        Assert.Equal(3, contexts.Count(c => !c.IsRegression));

        var regressedEvent = contexts.First(c => c.IsRegression).Event;
        Assert.Equal(utcNow.AddMinutes(-1), regressedEvent.Date);
        Assert.Equal("1.0.1-rc3", regressedEvent.GetVersion());
    }

    [Theory]
    [InlineData(-3, "1.0.1")]
    [InlineData(-1, "1.0.2")]
    public async Task RunAsync_MixedVersionsForFixedStack_DiscardsOnlyOlderVersionEvents(int olderEventMinutes, string regressedVersion)
    {
        // Arrange
        var utcNow = TimeProvider.GetUtcNow();
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        organization.HasPremiumFeatures = true;
        var project = _projectData.GenerateSampleProject();
        var ev = _eventData.GenerateEvent(projectId: project.Id, organizationId: organization.Id, occurrenceDate: utcNow.AddMinutes(-5));
        var context = new EventContext(ev, organization, project);
        await _pipeline.RunAsync(context);
        await RefreshDataAsync();

        Assert.False(context.HasError, context.ErrorMessage);
        ev = await _eventRepository.GetByIdAsync(ev.Id);
        Assert.NotNull(ev);

        var stack = await _stackRepository.GetByIdAsync(ev.StackId);
        Assert.NotNull(stack);
        stack.MarkFixed(new SemanticVersion(1, 0, 1), TimeProvider);
        await _stackRepository.SaveAsync(stack, o => o.Cache());

        project.NotificationSettings[TestConstants.UserId] = new NotificationSettings { ReportEventRegressions = true };
        var notificationQueue = GetService<IQueue<EventNotification>>();
        var olderContext = new EventContext(_eventData.GenerateEvent(stackId: ev.StackId, projectId: project.Id, organizationId: organization.Id, occurrenceDate: utcNow.AddMinutes(olderEventMinutes), semver: "1.0.0"), organization, project);
        var newerContext = new EventContext(_eventData.GenerateEvent(stackId: ev.StackId, projectId: project.Id, organizationId: organization.Id, occurrenceDate: utcNow.AddMinutes(-2), semver: regressedVersion), organization, project);
        var latestContext = new EventContext(_eventData.GenerateEvent(stackId: ev.StackId, projectId: project.Id, organizationId: organization.Id, occurrenceDate: utcNow, semver: "1.0.3"), organization, project);
        await RefreshDataAsync();

        // Act
        await _pipeline.RunAsync([latestContext, olderContext, newerContext]);

        // Assert
        Assert.False(olderContext.HasError, olderContext.ErrorMessage);
        Assert.False(newerContext.HasError, newerContext.ErrorMessage);
        Assert.False(latestContext.HasError, latestContext.ErrorMessage);
        Assert.True(olderContext.IsDiscarded);
        Assert.True(olderContext.IsCancelled);
        Assert.False(olderContext.IsProcessed);
        Assert.False(olderContext.IsRegression);
        Assert.False(newerContext.IsDiscarded);
        Assert.True(newerContext.IsRegression);
        Assert.True(newerContext.IsProcessed);
        Assert.False(latestContext.IsDiscarded);
        Assert.False(latestContext.IsRegression);
        Assert.True(latestContext.IsProcessed);
        Assert.Equal(StackStatus.Regressed, newerContext.Stack?.Status);
        Assert.Equal(StackStatus.Regressed, latestContext.Stack?.Status);

        var savedEvent = await _eventRepository.GetByIdAsync(newerContext.Event.Id);
        Assert.NotNull(savedEvent);
        Assert.Equal(regressedVersion, savedEvent.GetVersion());
        var savedStack = await _stackRepository.GetByIdAsync(stack.Id);
        Assert.Equal(StackStatus.Regressed, savedStack?.Status);

        var queueStats = await notificationQueue.GetQueueStatsAsync();
        Assert.Equal(1, queueStats.Queued);
        var notification = await notificationQueue.DequeueAsync(TestCancellationToken);
        Assert.NotNull(notification);
        Assert.Equal(newerContext.Event.Id, notification.Value.EventId);
        Assert.True(notification.Value.IsRegression);
        await notification.CompleteAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EnsureIncludePrivateInformationIsRespectedAsync(bool includePrivateInformation)
    {
        var project = _projectData.GenerateSampleProject();
        project.Configuration.Settings.Add(SettingsDictionary.KnownKeys.IncludePrivateInformation, includePrivateInformation.ToString());

        var contexts = new List<EventContext> {
                new(new PersistentEvent {
                    ProjectId = TestConstants.ProjectId,
                    OrganizationId = TestConstants.OrganizationId,
                    Message = "Test Exception",
                    Date = DateTime.UtcNow,
                    Type = Event.KnownTypes.Error,
                    Data = new DataDictionary {
                        { "@error", new Error { Message = "Test Exception", Type = "Error" } },
                        { "@request", new RequestInfo { Path = "/test", ClientIpAddress = "127.0.0.1", Cookies = new Dictionary<string, string> {{ "test", "test" }}, PostData = "test", QueryString = new Dictionary<string, string> {{ "test", "test" }}} },
                        { "@environment", new EnvironmentInfo { IpAddress = "127.0.0.1", OSName = "Windows", MachineName = "Test" } },
                        { "@user", new UserInfo { Identity = "test@exceptionless.com" } },
                        { "@user_description", new UserDescription { EmailAddress = "test@exceptionless.com", Description = "test" } }
                    }
                }, _organizationData.GenerateSampleOrganization(_billingManager, _plans), project)
            };

        await _pipeline.RunAsync(contexts);
        var context = contexts.Single();
        Assert.False(context.HasError);

        var requestInfo = context.Event.GetRequestInfo(_serializer, _logger);
        var environmentInfo = context.Event.GetEnvironmentInfo(_serializer, _logger);
        var userInfo = context.Event.GetUserIdentity(_serializer, _logger);
        var userDescription = context.Event.GetUserDescription(_serializer, _logger);

        Assert.Equal("/test", requestInfo?.Path);
        Assert.Equal("Windows", environmentInfo?.OSName);
        Assert.Equal("test", userDescription?.Description);
        if (includePrivateInformation)
        {
            Assert.NotNull(requestInfo?.ClientIpAddress);
            Assert.NotNull(requestInfo.Cookies);
            Assert.Single(requestInfo.Cookies);
            Assert.NotNull(requestInfo.PostData);
            Assert.NotNull(requestInfo.QueryString);
            Assert.Single(requestInfo.QueryString);

            Assert.NotNull(environmentInfo?.IpAddress);
            Assert.NotNull(environmentInfo.MachineName);

            Assert.NotNull(userInfo?.Identity);
            Assert.NotNull(userDescription?.EmailAddress);
        }
        else
        {
            Assert.Null(requestInfo?.ClientIpAddress);
            Assert.NotNull(requestInfo?.Cookies);
            Assert.Empty(requestInfo.Cookies);
            Assert.Null(requestInfo.PostData);
            Assert.NotNull(requestInfo?.QueryString);
            Assert.Empty(requestInfo.QueryString);

            Assert.Null(environmentInfo?.IpAddress);
            Assert.Null(environmentInfo?.MachineName);

            Assert.Null(userInfo);
            Assert.Null(userDescription?.EmailAddress);
        }
    }

    [Fact]
    public async Task WillHandleDiscardedStack()
    {
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();

        var ev = _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, type: Event.KnownTypes.Log, source: "test", occurrenceDate: DateTimeOffset.Now);
        var context = await _pipeline.RunAsync(ev, organization, project);
        Assert.True(context.IsProcessed);
        Assert.False(context.HasError);
        Assert.False(context.IsCancelled);
        Assert.False(context.IsDiscarded);
        await RefreshDataAsync();

        var stack = context.Stack;
        Assert.NotNull(stack);
        Assert.Equal(StackStatus.Open, stack.Status);

        stack.Status = StackStatus.Discarded;
        stack = await _stackRepository.SaveAsync(stack, o => o.ImmediateConsistency());

        ev = _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, type: Event.KnownTypes.Log, source: "test", occurrenceDate: DateTimeOffset.Now);
        context = await _pipeline.RunAsync(ev, organization, project);
        Assert.False(context.IsProcessed);
        Assert.False(context.HasError);
        Assert.True(context.IsCancelled);
        Assert.True(context.IsDiscarded);
        await RefreshDataAsync();

        ev = _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, type: Event.KnownTypes.Log, source: "test", occurrenceDate: DateTimeOffset.Now);
        context = await _pipeline.RunAsync(ev, organization, project);
        Assert.False(context.IsProcessed);
        Assert.False(context.HasError);
        Assert.True(context.IsCancelled);
        Assert.True(context.IsDiscarded);
    }

    [Theory]
    [InlineData(StackStatus.Regressed, false, null, null)]
    [InlineData(StackStatus.Fixed, true, "1.0.0", null)] // A fixed stack should not be marked as regressed if the event has no version.
    [InlineData(StackStatus.Regressed, false, null, "1.0.0")]
    [InlineData(StackStatus.Regressed, false, "1.0.0", "1.0.0")] // A fixed stack should not be marked as regressed if the event has the same version.
    [InlineData(StackStatus.Fixed, true, "2.0.0", "1.0.0")]
    [InlineData(StackStatus.Regressed, false, null, "1.0.1")]
    [InlineData(StackStatus.Regressed, false, "1.0.0", "1.0.1")]
    public async Task CanDiscardStackEventsBasedOnEventVersion(StackStatus expectedStatus, bool expectedDiscard, string? stackFixedInVersion, string? eventSemanticVersion)
    {
        var organization = await _organizationRepository.GetByIdAsync(TestConstants.OrganizationId, o => o.Cache());
        Assert.NotNull(organization);
        var project = await _projectRepository.GetByIdAsync(TestConstants.ProjectId, o => o.Cache());
        Assert.NotNull(project);

        var ev = _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, type: Event.KnownTypes.Log, source: "test", occurrenceDate: DateTimeOffset.Now);
        ev.Environment = "staging";
        var context = await _pipeline.RunAsync(ev, organization, project);

        var stack = context.Stack;
        Assert.NotNull(stack);
        Assert.Equal(StackStatus.Open, stack.Status);

        Assert.True(context.IsProcessed);
        Assert.False(context.HasError);
        Assert.False(context.IsCancelled);
        Assert.False(context.IsDiscarded);

        var semanticVersionParser = GetService<SemanticVersionParser>();
        var fixedInVersion = semanticVersionParser.Parse(stackFixedInVersion);
        stack.MarkFixed(fixedInVersion, TimeProvider);
        await _stackRepository.SaveAsync(stack, o => o.ImmediateConsistency());

        await RefreshDataAsync();
        ev = _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, type: Event.KnownTypes.Log, source: "test", occurrenceDate: DateTimeOffset.Now, semver: eventSemanticVersion);
        ev.Environment = "production";
        context = await _pipeline.RunAsync(ev, organization, project);

        stack = context.Stack;
        Assert.NotNull(stack);
        Assert.Equal(expectedStatus, stack.Status);
        Assert.Equal(expectedDiscard, context.IsCancelled);
        Assert.Equal(expectedDiscard, context.IsDiscarded);
    }

    [Theory]
    [InlineData("1.0.0", null)] // A fixed stack should not be marked as regressed if the event has no version.
    [InlineData("2.0.0", "1.0.0")]
    public async Task WillNotDiscardStackEventsBasedOnEventVersionWithFreePlan(string stackFixedInVersion, string? eventSemanticVersion)
    {
        var organization = await _organizationRepository.GetByIdAsync(TestConstants.OrganizationId3, o => o.Cache());
        Assert.NotNull(organization);

        var plans = GetService<BillingPlans>();
        Assert.Equal(plans.FreePlan.Id, organization.PlanId);

        var project = await _projectRepository.AddAsync(_projectData.GenerateProject(organizationId: organization.Id), o => o.ImmediateConsistency().Cache());

        var ev = _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, type: Event.KnownTypes.Log, source: "test", occurrenceDate: DateTimeOffset.Now);
        var context = await _pipeline.RunAsync(ev, organization, project);

        var stack = context.Stack;
        Assert.NotNull(stack);
        Assert.Equal(StackStatus.Open, stack.Status);

        Assert.True(context.IsProcessed);
        Assert.False(context.HasError);
        Assert.False(context.IsCancelled);
        Assert.False(context.IsDiscarded);

        var semanticVersionParser = GetService<SemanticVersionParser>();
        var fixedInVersion = semanticVersionParser.Parse(stackFixedInVersion);
        stack.MarkFixed(fixedInVersion, TimeProvider);
        await _stackRepository.SaveAsync(stack, o => o.ImmediateConsistency());

        await RefreshDataAsync();
        ev = _eventData.GenerateEvent(organizationId: organization.Id, projectId: project.Id, type: Event.KnownTypes.Log, source: "test", occurrenceDate: DateTimeOffset.Now, semver: eventSemanticVersion);
        context = await _pipeline.RunAsync(ev, organization, project);

        stack = context.Stack;
        Assert.NotNull(stack);
        Assert.Equal(StackStatus.Fixed, stack.Status);
        Assert.False(context.IsCancelled);
        Assert.False(context.IsDiscarded);
    }

    [Theory]
    [MemberData(nameof(Events))]
    public async Task ProcessEventsAsync(string errorFilePath)
    {
        var pipeline = GetService<EventPipeline>();
        var parserPluginManager = GetService<EventParserPluginManager>();
        var events = parserPluginManager.ParseEvents(Encoding.UTF8.GetBytes(await File.ReadAllTextAsync(errorFilePath, TestCancellationToken)), Encoding.UTF8, 2, "exceptionless/2.0.0.0");
        Assert.NotNull(events);
        Assert.True(events.Count > 0);

        foreach (var ev in events)
        {
            ev.Date = DateTime.UtcNow;
            ev.ProjectId = TestConstants.ProjectId;
            ev.OrganizationId = TestConstants.OrganizationId;
        }

        var contexts = await pipeline.RunAsync(events, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.True(contexts.All(c => c.IsProcessed));
        Assert.True(contexts.All(c => !c.IsCancelled));
        Assert.True(contexts.All(c => !c.HasError));
    }

    [Fact]
    public async Task PipelinePerformanceAsync()
    {
        var parserPluginManager = GetService<EventParserPluginManager>();
        var pipeline = GetService<EventPipeline>();
        var startDate = DateTimeOffset.Now.SubtractHours(1);
        int totalBatches = 0;
        int totalEvents = 0;

        var sw = new Stopwatch();

        string path = Path.Combine("..", "..", "..", "Pipeline", "Data");
        foreach (string file in Directory.GetFiles(path, "*.json", SearchOption.AllDirectories))
        {
            var events = parserPluginManager.ParseEvents(await File.ReadAllBytesAsync(file, TestCancellationToken), Encoding.UTF8, 2, "exceptionless/2.0.0.0");
            Assert.NotNull(events);
            Assert.True(events.Count > 0);

            foreach (var ev in events)
            {
                ev.Date = startDate;
                ev.ProjectId = TestConstants.ProjectId;
                ev.OrganizationId = TestConstants.OrganizationId;
            }

            sw.Start();
            var contexts = await pipeline.RunAsync(events, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
            sw.Stop();

            Assert.True(contexts.All(c => c.IsProcessed));
            Assert.True(contexts.All(c => !c.IsCancelled));
            Assert.True(contexts.All(c => !c.HasError));

            startDate = startDate.AddSeconds(5);
            totalBatches++;
            totalEvents += events.Count;
        }

        _logger.LogInformation("Took {Duration:g} to process {EventCount} with an average post size of {AveragePostSize}", sw.Elapsed, totalEvents, Math.Round(totalEvents * 1.0 / totalBatches, 4));
    }

    [Fact(Skip = "Used to create performance data from the queue directory")]
    public async Task GeneratePerformanceDataAsync()
    {
        int currentBatchCount = 0;
        var parserPluginManager = GetService<EventParserPluginManager>();
        string dataDirectory = Path.GetFullPath(Path.Combine("..", "..", "..", "Pipeline", "Data"));

        foreach (string file in Directory.GetFiles(dataDirectory))
            File.Delete(file);

        var mappedUsers = new Dictionary<string, UserInfo>();
        var mappedIPs = new Dictionary<string, string>();
        var storage = new FolderFileStorage(new FolderFileStorageOptions
        {
            Folder = Path.GetFullPath(Path.Combine("..", "..", "..", "src")),
            LoggerFactory = Log
        });

        foreach (var file in await storage.GetFileListAsync(Path.Combine("Exceptionless.Web", "storage", "q", "*"), cancellationToken: TestCancellationToken))
        {
            byte[]? data = await storage.GetFileContentsRawAsync(Path.ChangeExtension(file.Path, ".payload"));
            Assert.NotNull(data);
            var eventPostInfo = await storage.GetObjectAsync<EventPostInfo>(file.Path, TestCancellationToken);
            if (!String.IsNullOrEmpty(eventPostInfo.ContentEncoding))
                data = data.Decompress(eventPostInfo.ContentEncoding, Int32.MaxValue)!;

            var encoding = Encoding.UTF8;
            if (!String.IsNullOrEmpty(eventPostInfo.CharSet))
                encoding = Encoding.GetEncoding(eventPostInfo.CharSet);

            var events = parserPluginManager.ParseEvents(data, encoding, eventPostInfo.ApiVersion, eventPostInfo.UserAgent);

            foreach (var ev in events)
            {
                ev.Date = new DateTimeOffset(new DateTime(2020, 1, 1));
                ev.ProjectId = null!;
                ev.OrganizationId = null!;
                ev.StackId = null!;

                if (ev.Message is not null)
                    ev.Message = RandomData.GetSentence();

                ev.Data ??= new DataDictionary();
                var keysToRemove = ev.Data.Keys.Where(k => !k.StartsWith('@') && k != "MachineName" && k != "job" && k != "host" && k != "process").ToList();
                foreach (string key in keysToRemove)
                    ev.Data.Remove(key);

                ev.Data.Remove(Event.KnownDataKeys.UserDescription);
                var identity = ev.GetUserIdentity(_serializer, _logger);
                if (identity?.Identity is not null)
                {
                    if (!mappedUsers.ContainsKey(identity.Identity))
                        mappedUsers.Add(identity.Identity, new UserInfo(Guid.NewGuid().ToString(), currentBatchCount.ToString()));

                    ev.SetUserIdentity(mappedUsers[identity.Identity]);
                }

                var request = ev.GetRequestInfo(_serializer, _logger);
                if (request is not null)
                {
                    request.Cookies?.Clear();
                    request.PostData = null;
                    request.QueryString?.Clear();
                    request.Referrer = null;
                    request.Host = RandomData.GetIp4Address();
                    request.Path = $"/{RandomData.GetWord(false)}/{RandomData.GetWord(false)}";
                    request.Data?.Clear();

                    if (request.ClientIpAddress is not null)
                    {
                        if (!mappedIPs.ContainsKey(request.ClientIpAddress))
                            mappedIPs.Add(request.ClientIpAddress, RandomData.GetIp4Address());

                        request.ClientIpAddress = mappedIPs[request.ClientIpAddress];
                    }
                }

                InnerError? error = ev.GetError(_serializer, _logger);
                while (error is not null)
                {
                    error.Message = RandomData.GetSentence();
                    error.Data?.Clear();
                    (error as Error)?.Modules.Clear();

                    error = error.Inner;
                }

                var environment = ev.GetEnvironmentInfo(_serializer, _logger);
                environment?.Data?.Clear();
            }

            // inject random session start events.
            if (currentBatchCount % 10 == 0)
                events.Insert(0, events[0].ToSessionStartEvent(_serializer, _logger));

            await storage.SaveObjectAsync(Path.Combine(dataDirectory, $"{currentBatchCount++}.json"), events, TestCancellationToken);
        }
    }

    public static TheoryData<string> Events
    {
        get
        {
            var result = new List<string>();
            foreach (string file in Directory.GetFiles(Path.Combine("..", "..", "..", "ErrorData"), "*.expected.json", SearchOption.AllDirectories))
                result.Add(file);

            return new TheoryData<string>(result);
        }
    }

    private async Task CreateProjectDataAsync(BillingPlan? plan = null)
    {
        foreach (var organization in _organizationData.GenerateSampleOrganizations(_billingManager, _plans))
        {
            if (plan is not null)
                _billingManager.ApplyBillingPlan(organization, plan, _userData.GenerateSampleUser());
            else if (organization.Id == TestConstants.OrganizationId3)
                _billingManager.ApplyBillingPlan(organization, _plans.FreePlan, _userData.GenerateSampleUser());
            else
                _billingManager.ApplyBillingPlan(organization, _plans.SmallPlan, _userData.GenerateSampleUser());

            if (organization.BillingPrice > 0)
            {
                organization.StripeCustomerId = "stripe_customer_id";
                organization.CardLast4 = "1234";
                organization.SubscribeDate = DateTime.UtcNow;
                organization.BillingChangeDate = DateTime.UtcNow;
                organization.BillingChangedByUserId = TestConstants.UserId;
            }

            if (organization.IsSuspended)
            {
                organization.SuspendedByUserId = TestConstants.UserId;
                organization.SuspensionCode = SuspensionCode.Billing;
                organization.SuspensionDate = DateTime.UtcNow;
            }

            await _organizationRepository.AddAsync(organization, o => o.ImmediateConsistency().Cache());
        }

        await _projectRepository.AddAsync(_projectData.GenerateSampleProjects(), o => o.ImmediateConsistency().Cache());

        foreach (var user in _userData.GenerateSampleUsers())
        {
            if (user.Id == TestConstants.UserId)
            {
                user.OrganizationIds.Add(TestConstants.OrganizationId2);
                user.OrganizationIds.Add(TestConstants.OrganizationId3);
            }

            if (!user.IsEmailAddressVerified)
                user.ResetVerifyEmailAddressTokenAndExpiration(TimeProvider);

            await _userRepository.AddAsync(user, o => o.ImmediateConsistency().Cache());
        }
    }

    [Fact]
    public async Task ErrorPlugin_SetsTargetInfo_AfterPipelineProcessing()
    {
        // Arrange - Create an error event with multiple stack frames
        var ev = GenerateEvent(type: Event.KnownTypes.Error);
        ev.Data = new DataDictionary
        {
            [Event.KnownDataKeys.Error] = new Error
            {
                Type = "System.InvalidOperationException",
                Message = "Test error for target info",
                StackTrace =
                [
                    new Exceptionless.Core.Models.Data.StackFrame
                    {
                        DeclaringNamespace = "TestApp.Services",
                        DeclaringType = "TestService",
                        Name = "DoWork"
                    },
                    new Exceptionless.Core.Models.Data.StackFrame
                    {
                        DeclaringNamespace = "TestApp.Controllers",
                        DeclaringType = "HomeController",
                        Name = "Index"
                    }
                ]
            }
        };

        // Act - Run through the pipeline
        var context = await _pipeline.RunAsync(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.False(context.HasError, context.ErrorMessage);

        // Fetch from ES to verify serialized form
        await RefreshDataAsync();
        var stored = await _eventRepository.GetByIdAsync(ev.Id);
        Assert.NotNull(stored);

        // Assert - @target should have computed strings, not raw Method object
        var error = stored.GetError(_serializer, _logger);
        Assert.NotNull(error);

        var targetInfo = error.Data?.GetValue<SettingsDictionary>(Error.KnownDataKeys.TargetInfo, _serializer);
        Assert.NotNull(targetInfo);
        Assert.True(targetInfo.TryGetValue("ExceptionType", out string? exceptionType), "@target should contain ExceptionType");
        Assert.Equal("System.InvalidOperationException", exceptionType);
        Assert.True(targetInfo.TryGetValue("Method", out string? method), "@target should contain Method");
        Assert.Contains("TestService.DoWork", method);

        // Assert - is_signature_target should be set on stack frames (FINDING-3b)
        Assert.NotNull(error.StackTrace);
        Assert.Equal(2, error.StackTrace.Count);
        Assert.True(error.StackTrace[0].IsSignatureTarget, "First frame should be signature target");
        Assert.False(error.StackTrace[1].IsSignatureTarget, "Second frame should not be signature target");
    }

    [Fact]
    public async Task SimpleErrorPlugin_SetsTargetInfo_AfterPipelineProcessing()
    {
        // Arrange - Create a simple error event with type and stack trace string
        var ev = GenerateEvent(type: Event.KnownTypes.Error);
        ev.Data = new DataDictionary
        {
            [Event.KnownDataKeys.SimpleError] = new SimpleError
            {
                Type = "System.ArgumentNullException",
                Message = "Value cannot be null",
                StackTrace = "at TestApp.Services.UserService.GetUser(String userId)"
            }
        };

        // Act - Run through the pipeline
        var context = await _pipeline.RunAsync(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.False(context.HasError, context.ErrorMessage);

        // Fetch from ES to verify serialized form
        await RefreshDataAsync();
        var stored = await _eventRepository.GetByIdAsync(ev.Id);
        Assert.NotNull(stored);

        // Assert - @target should exist with ExceptionType from SimpleErrorPlugin
        var error = stored.GetSimpleError(_serializer, _logger);
        Assert.NotNull(error);

        var targetInfo = error.Data?.GetValue<SettingsDictionary>(Error.KnownDataKeys.TargetInfo, _serializer);
        Assert.NotNull(targetInfo);
        Assert.True(targetInfo.TryGetValue("ExceptionType", out string? exceptionType), "@target should contain ExceptionType");
        Assert.Equal("System.ArgumentNullException", exceptionType);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task ErrorPlugin_UserNamespaces_AreReadFromProjectDataNotClientConfiguration(bool storedInProjectData, int expectedTargetFrame)
    {
        // Arrange
        var ev = GenerateEvent(type: Event.KnownTypes.Error);
        ev.Data = new DataDictionary
        {
            [Event.KnownDataKeys.Error] = new Error
            {
                Type = "System.InvalidOperationException",
                Message = "Test error for user namespaces",
                StackTrace =
                [
                    new Exceptionless.Core.Models.Data.StackFrame { DeclaringNamespace = "TestApp.Services", DeclaringType = "TestService", Name = "DoWork" },
                    new Exceptionless.Core.Models.Data.StackFrame { DeclaringNamespace = "TestApp.Controllers", DeclaringType = "HomeController", Name = "Index" }
                ]
            }
        };

        var project = _projectData.GenerateSampleProject();
        if (storedInProjectData)
            project.Data!["UserNamespaces"] = "TestApp.Controllers";
        else
            project.Configuration.Settings["UserNamespaces"] = "TestApp.Controllers";

        // Act
        var context = await _pipeline.RunAsync(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), project);

        // Assert
        Assert.False(context.HasError, context.ErrorMessage);
        await RefreshDataAsync();
        var error = (await _eventRepository.GetByIdAsync(ev.Id))?.GetError(_serializer, _logger);
        Assert.NotNull(error?.StackTrace);
        Assert.Equal(expectedTargetFrame is 0, error.StackTrace[0].IsSignatureTarget);
        Assert.Equal(expectedTargetFrame is 1, error.StackTrace[1].IsSignatureTarget);
    }

    private PersistentEvent GenerateEvent(DateTimeOffset? occurrenceDate = null, string? userIdentity = null, string? type = null, string? sessionId = null)
    {
        occurrenceDate ??= DateTimeOffset.Now;
        return _eventData.GenerateEvent(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, generateTags: false, generateData: false, occurrenceDate: occurrenceDate, userIdentity: userIdentity, type: type, sessionId: sessionId);
    }
}
