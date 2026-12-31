using System.Diagnostics.Metrics;
using System.Text;
using Exceptionless.Core;
using Exceptionless.Core.Billing;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Jobs;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Billing;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Repositories.Configuration;
using Exceptionless.Core.Services;
using Exceptionless.Core.Validation;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Lock;
using Foundatio.Queues;
using Foundatio.Repositories;
using Foundatio.Repositories.Utility;
using Foundatio.Serializer;
using Foundatio.Storage;
using Moq;
using Xunit;
using DataDictionary = Exceptionless.Core.Models.DataDictionary;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace Exceptionless.Tests.Jobs;

public class EventPostJobTests : IntegrationTestsBase
{
    private readonly EventPostsJob _job;
    private readonly IFileStorage _storage;
    private readonly OrganizationData _organizationData;
    private readonly IOrganizationRepository _organizationRepository;
    private readonly ProjectData _projectData;
    private readonly IProjectRepository _projectRepository;
    private readonly IStackRepository _stackRepository;
    private readonly EventData _eventData;
    private readonly IEventRepository _eventRepository;
    private readonly IQueue<EventPost> _eventQueue;
    private readonly UserData _userData;
    private readonly IUserRepository _userRepository;
    private readonly UsageService _usageService;
    private readonly ITextSerializer _serializer;
    private readonly EventPostService _eventPostService;
    private readonly IQueue<EventNotification> _notificationQueue;
    private readonly StackService _stackService;
    private readonly BillingManager _billingManager;
    private readonly BillingPlans _plans;
    private readonly AppOptions _options;

    public EventPostJobTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        Log.SetLogLevel<EventPostsJob>(LogLevel.Debug);
        _job = GetService<EventPostsJob>();
        _eventQueue = GetService<IQueue<EventPost>>();
        _storage = GetService<IFileStorage>();
        _eventPostService = new EventPostService(_eventQueue, _storage, TimeProvider, Log);
        _notificationQueue = GetService<IQueue<EventNotification>>();
        _stackService = GetService<StackService>();
        _organizationData = GetService<OrganizationData>();
        _organizationRepository = GetService<IOrganizationRepository>();
        _projectData = GetService<ProjectData>();
        _projectRepository = GetService<IProjectRepository>();
        _stackRepository = GetService<IStackRepository>();
        _eventData = GetService<EventData>();
        _eventRepository = GetService<IEventRepository>();
        _userData = GetService<UserData>();
        _userRepository = GetService<IUserRepository>();
        _usageService = GetService<UsageService>();
        _serializer = GetService<ITextSerializer>();
        _billingManager = GetService<BillingManager>();
        _plans = GetService<BillingPlans>();
        _options = GetService<AppOptions>();
    }

    protected override async Task ResetDataAsync()
    {
        // The queue retries an abandoned post after a minute, even when the queue was deleted since. Freeze time so that a later test does not get the post.
        TimeProvider.SetUtcNow(TimeProvider.GetUtcNow());

        await base.ResetDataAsync();
        await _eventQueue.DeleteQueueAsync();
        await CreateDataAsync();
    }

    [Fact]
    public async Task CanRunJob()
    {
        var ev = GenerateEvent();
        Assert.NotNull(await EnqueueEventPostAsync(ev));
        Assert.Equal(1, (await _eventQueue.GetQueueStatsAsync()).Enqueued);
        var files = await _storage.GetFileListAsync(cancellationToken: TestCancellationToken);
        Assert.Single(files);

        var result = await _job.RunAsync(TestCancellationToken);
        Assert.True(result.IsSuccess);

        var stats = await _eventQueue.GetQueueStatsAsync();
        Assert.Equal(1, stats.Dequeued);
        Assert.Equal(1, stats.Completed);

        await RefreshDataAsync();
        Assert.Equal(1, await _eventRepository.CountAsync());

        files = await _storage.GetFileListAsync(cancellationToken: TestCancellationToken);
        Assert.Empty(files);
    }

    [Fact]
    public async Task CanRunJobWithDiscardedEventUsage()
    {
        var organization = await _organizationRepository.GetByIdAsync(TestConstants.OrganizationId);
        Assert.NotNull(organization);
        var usage = await _usageService.GetUsageAsync(organization.Id);
        Assert.Equal(0, usage.CurrentUsage.Total);

        usage = await _usageService.GetUsageAsync(organization.Id);
        Assert.Equal(0, usage.CurrentUsage.Total);
        Assert.Equal(0, usage.CurrentUsage.Blocked);

        var ev = GenerateEvent(type: Event.KnownTypes.Log, source: "test", userIdentity: "test1");
        Assert.NotNull(await EnqueueEventPostAsync(ev));

        var result = await _job.RunAsync(TestCancellationToken);
        Assert.True(result.IsSuccess);

        await RefreshDataAsync();
        var events = await _eventRepository.GetAllAsync();
        Assert.Equal(2, events.Total);
        var logEvent = events.Documents.Single(e => String.Equals(e.Type, Event.KnownTypes.Log));
        Assert.NotNull(logEvent);
        var sessionEvent = events.Documents.Single(e => String.Equals(e.Type, Event.KnownTypes.Session));
        Assert.NotNull(sessionEvent);

        usage = await _usageService.GetUsageAsync(organization.Id);
        Assert.Equal(1, usage.CurrentUsage.Total);
        Assert.Equal(0, usage.CurrentUsage.Blocked);

        // Mark the stack as discarded
        var logStack = await _stackRepository.GetByIdAsync(logEvent.StackId);
        Assert.NotNull(logStack);
        logStack.Status = StackStatus.Discarded;
        await _stackRepository.SaveAsync(logStack, o => o.ImmediateConsistency());

        var sessionStack = await _stackRepository.GetByIdAsync(sessionEvent.StackId);
        Assert.NotNull(sessionStack);
        sessionStack.Status = StackStatus.Discarded;
        await _stackRepository.SaveAsync(sessionStack, o => o.ImmediateConsistency());

        // Verify job processed discarded events.
        Assert.NotNull(await EnqueueEventPostAsync([
            GenerateEvent(type: Event.KnownTypes.Session, sessionId: "abcdefghi"),
            GenerateEvent(type: Event.KnownTypes.Log, source: "test", sessionId: "abcdefghi"),
            GenerateEvent(type: Event.KnownTypes.Log, source: "test", userIdentity: "test3")
        ]));

        result = await _job.RunAsync(TestCancellationToken);
        Assert.True(result.IsSuccess);

        await RefreshDataAsync();
        events = await _eventRepository.GetAllAsync();
        Assert.Equal(3, events.Total);

        usage = await _usageService.GetUsageAsync(organization.Id);
        Assert.Equal(1, usage.CurrentUsage.Total);
        Assert.Equal(0, usage.CurrentUsage.Blocked);
    }

    [Fact]
    public async Task CanRunJobWithEnvironmentDiscardsCountedAsDiscardedUsageOnly()
    {
        // Arrange
        var project = await _projectRepository.GetByIdAsync(TestConstants.ProjectId);
        Assert.NotNull(project);
        project.DiscardUnlistedEnvironments = true;
        project.DiscardEventsWithoutEnvironment = true;
        project.Environments = [new ProjectEnvironment { Name = "Production" }];
        await _projectRepository.SaveAsync(project, o => o.Cache().ImmediateConsistency());

        var listed = GenerateEvent(type: Event.KnownTypes.Log, source: "test");
        listed.Environment = "PRODUCTION";
        var typo = GenerateEvent(type: Event.KnownTypes.Log, source: "test");
        typo.Environment = "Prodution";
        var missing = GenerateEvent(type: Event.KnownTypes.Log, source: "test");
        await EnqueueEventPostAsync([listed, typo, missing]);

        // Act
        var result = await _job.RunAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        Assert.True(result.IsSuccess);
        var usage = await _usageService.GetUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId);
        Assert.Equal(1, usage.CurrentUsage.Total);
        Assert.Equal(2, usage.CurrentUsage.Discarded);
        Assert.Equal(0, usage.CurrentUsage.Blocked);
        Assert.Equal(1, await _eventRepository.CountAsync());
        Assert.Equal(1, await _stackRepository.CountAsync());
        Assert.Equal(["PRODUCTION"], (await _eventRepository.GetAllAsync()).Documents.Select(e => e.Environment));
    }

    [Fact]
    public async Task RunAsync_RetryingParsedBatch_PreservesEnvironmentWithoutCustomData()
    {
        // Arrange
        var production = GenerateEvent(type: Event.KnownTypes.Log);
        production.Environment = "Production";
        var staging = GenerateEvent(type: Event.KnownTypes.Log);
        staging.Environment = "Staging";
        await EnqueueEventPostAsync([production, staging]);

        var services = GetService<IServiceProvider>();
        var failingPipeline = new FailingPipeline(services, _options, Log);
        var failingJob = ActivatorUtilities.CreateInstance<EventPostsJob>(services, failingPipeline);

        // Act
        var failingResult = await failingJob.RunAsync(TestCancellationToken);
        var queueStats = await _eventQueue.GetQueueStatsAsync();

        var firstRetryResult = await _job.RunAsync(TestCancellationToken);
        var secondRetryResult = await _job.RunAsync(TestCancellationToken);
        await RefreshDataAsync();
        var events = (await _eventRepository.GetAllAsync()).Documents;

        // Assert
        Assert.True(failingResult.IsSuccess);
        Assert.Equal(3, queueStats.Enqueued);
        Assert.True(firstRetryResult.IsSuccess);
        Assert.True(secondRetryResult.IsSuccess);
        Assert.Equal(new[] { "Production", "Staging" }, events.Select(ev => ev.Environment).Order(StringComparer.Ordinal).ToArray());
        Assert.All(events, ev => Assert.False(ev.Data?.ContainsKey("environment") ?? false));
    }

    [Fact]
    public async Task RunAsync_RetryingUtf16Batch_PreservesMessages()
    {
        // Arrange
        var first = GenerateEvent(type: Event.KnownTypes.Log);
        first.Message = "Café";
        var second = GenerateEvent(type: Event.KnownTypes.Log);
        second.Message = "Zürich";
        string json = Encoding.UTF8.GetString(_serializer.SerializeToBytes(new List<PersistentEvent> { first, second }));
        using var stream = new MemoryStream(Encoding.Unicode.GetBytes(json));
        await _eventPostService.EnqueueAsync(new EventPost(_options.EnableArchive)
        {
            OrganizationId = first.OrganizationId,
            ProjectId = first.ProjectId,
            ApiVersion = 2,
            CharSet = "utf-16",
            MediaType = "application/json",
            UserAgent = "exceptionless-test"
        }, stream, TestCancellationToken);

        var services = GetService<IServiceProvider>();
        var failingPipeline = new FailingPipeline(services, _options, Log);
        var failingJob = ActivatorUtilities.CreateInstance<EventPostsJob>(services, failingPipeline);

        // Act
        await failingJob.RunAsync(TestCancellationToken);
        await _job.RunAsync(TestCancellationToken);
        await _job.RunAsync(TestCancellationToken);
        await RefreshDataAsync();
        var events = (await _eventRepository.GetAllAsync()).Documents;

        // Assert
        Assert.Equal(["Café", "Zürich"], events.Select(ev => ev.Message).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task RunAsync_RecordingUsageFails_DoesNotSaveEventsTwice()
    {
        // Arrange
        var utcNow = TimeProvider.GetUtcNow();
        TimeProvider.SetUtcNow(utcNow);
        int usageBucket = utcNow.UtcDateTime.Floor(TimeSpan.FromMinutes(5)).ToEpoch();
        var cache = GetService<ICacheClient>();
        // The usage service adds the organization to this list, which fails while the key holds text.
        await cache.SetAsync($"usage:{usageBucket}:organizations", "not a list");
        await EnqueueEventPostAsync([GenerateEvent(type: Event.KnownTypes.Log), GenerateEvent(type: Event.KnownTypes.Log)]);

        // Act
        await _job.RunUntilEmptyAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        Assert.Equal(2, await _eventRepository.CountAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => _usageService.IncrementTotalAsync(TestConstants.OrganizationId, TestConstants.ProjectId));
    }

    [Fact]
    public async Task RunAsync_StacksCannotBeListedForSave_SavesEventsOnceAndCountsThemLater()
    {
        // Arrange
        var cache = GetService<ICacheClient>();
        var stackService = GetService<StackService>();
        var stackRepository = GetService<IStackRepository>();
        await EnqueueEventPostAsync(GenerateLogEvent(null));
        await _job.RunUntilEmptyAsync(TestCancellationToken);
        // Stacks are added to this list, which fails while the key holds text.
        await cache.SetAsync(StackService.GetStackOccurrenceSetCacheKey(), "not a list");
        await EnqueueEventPostAsync([GenerateLogEvent(null), GenerateLogEvent(null)]);
        await _job.RunUntilEmptyAsync(TestCancellationToken);
        await cache.RemoveAsync(StackService.GetStackOccurrenceSetCacheKey());
        await EnqueueEventPostAsync(GenerateLogEvent(null));

        // Act
        await _job.RunUntilEmptyAsync(TestCancellationToken);
        await stackService.SaveStackUsagesAsync(cancellationToken: TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        var stack = Assert.Single((await stackRepository.GetAllAsync()).Documents);
        Assert.Equal(4, await _eventRepository.CountAsync());
        Assert.Equal(4, stack.TotalOccurrences);
    }

    [Theory]
    [InlineData("reference-")]
    [InlineData("invalid reference ")]
    public async Task RunAsync_BatchThrows_SavesOtherEventsOnRetry(string referenceIdPrefix)
    {
        // Arrange
        var events = Enumerable.Range(1, 5).Select(number => GenerateLogEvent($"{referenceIdPrefix}{number}", $"event {number}")).ToList();
        // The stack for this event fails validation, which fails the whole batch.
        events[2].Type = new string('a', 101);
        await EnqueueEventPostAsync(events);

        // Act
        await _job.RunUntilEmptyAsync(TestCancellationToken);
        await RefreshDataAsync();
        var savedEvents = (await _eventRepository.GetAllAsync()).Documents;

        // Assert
        Assert.Equal(["event 1", "event 2", "event 4", "event 5"], savedEvents.Select(ev => ev.Message).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task RunAsync_SavingBatchFailsOnce_SavesEventsOnRetry()
    {
        // Arrange
        using var handler = FailFirstSave();
        await EnqueueEventPostAsync([GenerateLogEvent("reference-1"), GenerateLogEvent("reference-2")]);

        // Act
        await _job.RunUntilEmptyAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        Assert.Equal(2, await _eventRepository.CountAsync());
    }

    [Fact]
    public async Task RunAsync_SavingSingleEventFailsOnce_SavesEventWhenQueueRedeliversPost()
    {
        // Arrange
        using var handler = FailFirstSave();
        await EnqueueEventPostAsync(GenerateLogEvent("reference-1"));

        // Act
        await _job.RunAsync(TestCancellationToken);
        var failedStats = await _eventQueue.GetQueueStatsAsync();
        await AdvanceUntilPostIsRequeuedAsync();
        await _job.RunAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        Assert.Equal(1, failedStats.Abandoned);
        Assert.Equal(1, await _eventRepository.CountAsync());
    }

    [Fact]
    public async Task RunAsync_PipelineThrowsForSingleEvent_ReleasesReferenceId()
    {
        // Arrange
        var failing = GenerateLogEvent("reference-1", "failing");
        // The stack for this event fails validation, which makes the pipeline throw.
        failing.Type = new string('a', 101);
        await EnqueueEventPostAsync(failing);
        await EnqueueEventPostAsync(GenerateLogEvent("reference-1", "valid"));

        // Act
        await _job.RunAsync(TestCancellationToken);
        var failedStats = await _eventQueue.GetQueueStatsAsync();
        await _job.RunAsync(TestCancellationToken);
        await RefreshDataAsync();
        var savedEvents = (await _eventRepository.GetAllAsync()).Documents;

        // Assert
        Assert.Equal(1, failedStats.Abandoned);
        Assert.Equal(2, failedStats.Enqueued);
        Assert.Equal("valid", Assert.Single(savedEvents).Message);
    }

    [Fact]
    public async Task ProcessBatchAsync_SavedEventsCannotBeChecked_FailsEventsSoTheyAreRetried()
    {
        // Arrange
        var configuration = GetService<ExceptionlessElasticConfiguration>();
        var validator = GetService<MiniValidationValidator>();
        var repository = new InterceptedLookupEventRepository(configuration, _options, validator, () => throw new InvalidOperationException("Simulated lookup failure"));
        using var handler = repository.DocumentsAdding.AddSyncHandler((_, _) => throw new InvalidOperationException("Simulated save failure"));
        var action = new SaveEventAction(repository, _options, Log);
        var organization = await _organizationRepository.GetByIdAsync(TestConstants.OrganizationId);
        var project = await _projectRepository.GetByIdAsync(TestConstants.ProjectId);
        Assert.NotNull(organization);
        Assert.NotNull(project);
        var context = new EventContext(GenerateLogEvent("reference-1"), organization, project);

        // Act
        await action.ProcessBatchAsync([context]);

        // Assert
        Assert.True(repository.IsLookupAttempted);
        Assert.False(context.IsSaved);
        Assert.Equal("Simulated save failure", context.ErrorMessage);
    }

    [Fact]
    public async Task ProcessBatchAsync_ElasticsearchRejectsOneEvent_OnlyFailsRejectedEvent()
    {
        // Arrange
        var action = GetService<SaveEventAction>();
        var organization = await _organizationRepository.GetByIdAsync(TestConstants.OrganizationId);
        var project = await _projectRepository.GetByIdAsync(TestConstants.ProjectId);
        Assert.NotNull(organization);
        Assert.NotNull(project);
        var valid = GenerateLogEvent("reference-1");
        var rejected = GenerateLogEvent("reference-2");
        // The version is mapped as text, so Elasticsearch rejects an object.
        rejected.Data = new DataDictionary { [Event.KnownDataKeys.Version] = new Dictionary<string, object> { ["major"] = 1 } };
        PersistentEvent[] events = [valid, rejected];
        foreach (var ev in events)
        {
            ev.OrganizationId = TestConstants.OrganizationId;
            ev.ProjectId = TestConstants.ProjectId;
            ev.StackId = TestConstants.StackId;
        }

        var contexts = events.Select(ev => new EventContext(ev, organization, project)).ToList();

        // Act
        await action.ProcessBatchAsync(contexts);

        // Assert
        Assert.Equal([true, false], contexts.Select(c => c.IsSaved));
        Assert.Equal([false, true], contexts.Select(c => c.HasError));
    }

    [Fact]
    public async Task ProcessBatchAsync_MarkingSavedEventAsFirstOccurrenceFails_StillReportsStackAsNew()
    {
        // Arrange
        var stackData = GetService<StackData>();
        var organization = await _organizationRepository.GetByIdAsync(TestConstants.OrganizationId);
        var project = await _projectRepository.GetByIdAsync(TestConstants.ProjectId);
        Assert.NotNull(organization);
        Assert.NotNull(project);
        var stack = stackData.GenerateStack(generateId: true, projectId: project.Id, organizationId: organization.Id);
        var rejected = new EventContext(GenerateLogEvent("reference-1"), organization, project) { IsNew = true, Stack = stack };
        rejected.Event.Id = ObjectId.GenerateNewId().ToString();
        var saved = new EventContext(GenerateLogEvent("reference-2"), organization, project) { Stack = stack };
        saved.Event.Id = ObjectId.GenerateNewId().ToString();
        var repository = new Mock<IEventRepository>();
        repository.Setup(r => r.AddAsync(It.IsAny<IEnumerable<PersistentEvent>>(), It.IsAny<ICommandOptions>())).ThrowsAsync(new InvalidOperationException("Simulated save failure"));
        repository.Setup(r => r.GetByIdsAsync(It.IsAny<Ids>(), It.IsAny<CommandOptionsDescriptor<PersistentEvent>>())).ReturnsAsync([saved.Event]);
        repository.Setup(r => r.MarkAsFirstOccurrenceAsync(saved.Event.Id)).ThrowsAsync(new InvalidOperationException("Simulated update failure"));
        var action = new SaveEventAction(repository.Object, _options, Log);

        // Act
        await action.ProcessBatchAsync([rejected, saved]);

        // Assert
        repository.VerifyAll();
        Assert.True(rejected.HasError);
        Assert.False(rejected.IsNew);
        Assert.False(saved.HasError);
        Assert.True(saved.IsNew);
    }

    [Fact]
    public async Task ProcessBatchAsync_SavedEventChangesBeforeItBecomesFirstOccurrence_KeepsTheChange()
    {
        // Arrange
        var configuration = GetService<ExceptionlessElasticConfiguration>();
        var validator = GetService<MiniValidationValidator>();
        var stackData = GetService<StackData>();
        var organization = await _organizationRepository.GetByIdAsync(TestConstants.OrganizationId);
        var project = await _projectRepository.GetByIdAsync(TestConstants.ProjectId);
        Assert.NotNull(organization);
        Assert.NotNull(project);
        var stack = stackData.GenerateStack(generateId: true, projectId: project.Id, organizationId: organization.Id);
        var events = new[] { GenerateLogEvent("reference-1"), GenerateLogEvent("reference-2") };
        foreach (var ev in events)
        {
            ev.OrganizationId = organization.Id;
            ev.ProjectId = project.Id;
            ev.StackId = stack.Id;
        }

        // The version is mapped as text, so Elasticsearch rejects an object.
        events[0].Data = new DataDictionary { [Event.KnownDataKeys.Version] = new Dictionary<string, object> { ["major"] = 1 } };
        events[1].Data = new DataDictionary { [Event.KnownDataKeys.Error] = new Error { Type = "TestException", Message = "Test" } };
        var rejected = new EventContext(events[0], organization, project) { IsNew = true, Stack = stack };
        var saved = new EventContext(events[1], organization, project) { Stack = stack };
        // A user description arrives after the event was saved, but before it becomes the first occurrence.
        PersistentEvent? savedEvent = null;
        var repository = new InterceptedLookupEventRepository(configuration, _options, validator, async () =>
        {
            savedEvent = await _eventRepository.GetByIdAsync(saved.Event.Id);
            if (savedEvent is null)
                return;

            savedEvent.SetUserDescription("user@example.com", "It broke");
            await _eventRepository.SaveAsync(savedEvent);
        });
        var action = new SaveEventAction(repository, _options, Log);

        // Act
        await action.ProcessBatchAsync([rejected, saved]);
        await RefreshDataAsync();
        var results = await _eventRepository.FindAsync(q => q.FilterExpression("error.type:TestException"));

        // Assert
        Assert.NotNull(savedEvent);
        Assert.True(rejected.HasError);
        Assert.True(saved.IsNew);
        var found = Assert.Single(results.Documents);
        Assert.True(found.IsFirstOccurrence);
        Assert.Equal("It broke", found.GetUserDescription(_serializer, _logger)?.Description);
        Assert.NotNull(found.Data);
        Assert.DoesNotContain("error", found.Data.Keys);
    }

    [Fact]
    public async Task RunAsync_ElasticsearchRejectsOneEvent_SavesOtherEventsOnce()
    {
        // Arrange
        var rejected = GenerateLogEvent("reference-2");
        // The version is mapped as text, so Elasticsearch rejects an object.
        rejected.Data = new DataDictionary { [Event.KnownDataKeys.Version] = new Dictionary<string, object> { ["major"] = 1 } };
        await EnqueueEventPostAsync([GenerateLogEvent("reference-1"), rejected, GenerateLogEvent(null, "no reference")]);

        // Act
        await _job.RunUntilEmptyAsync(TestCancellationToken);
        await RefreshDataAsync();
        var savedEvents = (await _eventRepository.GetAllAsync()).Documents;

        // Assert
        Assert.Equal(["no reference", "reference-1"], savedEvents.Select(ev => ev.Message).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task RunAsync_StepAfterSavingFails_DoesNotSaveEventsTwice(int eventCount)
    {
        // Arrange
        await EnqueueEventPostAsync(GenerateLogEvent("reference-0"));
        await _job.RunAsync(TestCancellationToken);
        // Updating the stack counters adds the stack to this list, which fails while the key holds text.
        var cache = GetService<ICacheClient>();
        await cache.SetAsync("usage:occurrences", "not a list");
        string?[] referenceIds = [null, "reference-1"];
        await EnqueueEventPostAsync(referenceIds.Take(eventCount).Select(referenceId => GenerateLogEvent(referenceId)).ToList());

        // Act
        await _job.RunUntilEmptyAsync(TestCancellationToken);
        await RefreshDataAsync();
        var queueStats = await _eventQueue.GetQueueStatsAsync();
        var usage = await _usageService.GetUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId);

        // Assert
        Assert.Equal(0, queueStats.Abandoned);
        Assert.Equal(1 + eventCount, await _eventRepository.CountAsync());
        Assert.Equal(1 + eventCount, usage.CurrentUsage.Total);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task RunAsync_SavingThrowsAfterEventsAreStored_DoesNotSaveEventsTwice(int eventCount)
    {
        // Arrange
        using var handler = _eventRepository.DocumentsAdded.AddHandler((_, _) => throw new InvalidOperationException("Simulated failure after indexing"));
        string?[] referenceIds = [null, "reference-1"];
        await EnqueueEventPostAsync(referenceIds.Take(eventCount).Select(referenceId => GenerateLogEvent(referenceId)).ToList());

        // Act
        await _job.RunUntilEmptyAsync(TestCancellationToken);
        var queueStats = await _eventQueue.GetQueueStatsAsync();
        await RefreshDataAsync();

        // Assert
        Assert.Equal(0, queueStats.Abandoned);
        Assert.Equal(eventCount, await _eventRepository.CountAsync());
    }

    [Theory]
    [InlineData(20, 2)]
    [InlineData(101, 4)]
    public async Task RunAsync_DuplicateReferenceIds_SavesOnlyTheFirstEvent(int lastEventTypeLength, int expectedPosts)
    {
        // Arrange
        await EnqueueEventPostAsync(GenerateLogEvent("already-saved"));
        await _job.RunAsync(TestCancellationToken);
        var last = GenerateLogEvent("last-event");
        // A type longer than 100 characters fails the whole batch, so every event that is not a duplicate is retried.
        last.Type = new string('a', lastEventTypeLength);
        await EnqueueEventPostAsync([GenerateLogEvent("already-saved", "duplicate"), GenerateLogEvent("same-post"), GenerateLogEvent("same-post", "duplicate"), last]);

        // Act
        await _job.RunUntilEmptyAsync(TestCancellationToken);
        await RefreshDataAsync();
        var savedEvents = (await _eventRepository.GetAllAsync()).Documents;
        var queueStats = await _eventQueue.GetQueueStatsAsync();

        // Assert
        Assert.Equal("already-saved", Assert.Single(savedEvents, ev => String.Equals(ev.ReferenceId, "already-saved", StringComparison.Ordinal)).Message);
        Assert.Equal("same-post", Assert.Single(savedEvents, ev => String.Equals(ev.ReferenceId, "same-post", StringComparison.Ordinal)).Message);
        // Another worker could save a retried duplicate before the original, so duplicates must not be retried.
        Assert.Equal(expectedPosts, queueStats.Enqueued);
    }

    [Fact]
    public async Task RunAsync_BatchThrowsWithDiscardedEvent_CountsDiscardedEventOnce()
    {
        // Arrange
        var discarded = GenerateLogEvent("discarded");
        discarded.Date = TimeProvider.GetUtcNow().AddYears(-20);
        var invalid = GenerateLogEvent("invalid");
        // A type longer than 100 characters fails the whole batch.
        invalid.Type = new string('a', 101);
        await EnqueueEventPostAsync([discarded, GenerateLogEvent("valid"), invalid]);

        // Act
        await _job.RunUntilEmptyAsync(TestCancellationToken);
        await RefreshDataAsync();
        var queueStats = await _eventQueue.GetQueueStatsAsync();
        var usage = await _usageService.GetUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId);

        // Assert
        Assert.Equal(3, queueStats.Enqueued);
        Assert.Equal(1, usage.CurrentUsage.Discarded);
        Assert.Equal(1, usage.CurrentUsage.Total);
    }

    [Fact]
    public async Task RunAsync_TwoWorkersWithSameReferenceId_SavesEventOnce()
    {
        // Arrange
        await EnqueueEventPostAsync(GenerateLogEvent("same-reference"));
        await EnqueueEventPostAsync(GenerateLogEvent("same-reference"));
        var secondWorker = GetService<EventPostsJob>();
        bool isSecondWorkerStarted = false;
        using var handler = _eventRepository.DocumentsAdding.AddHandler(async (_, _) =>
        {
            if (isSecondWorkerStarted)
                return;

            // Process the second post while the first event is accepted but not saved yet.
            isSecondWorkerStarted = true;
            await secondWorker.RunAsync(TestCancellationToken);
        });

        // Act
        await _job.RunAsync(TestCancellationToken);
        var queueStats = await _eventQueue.GetQueueStatsAsync();
        await RefreshDataAsync();

        // Assert
        Assert.Equal(2, queueStats.Completed);
        Assert.Equal(1, await _eventRepository.CountAsync());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task RunAsync_SavingFirstEventsOfStackFailsOnce_ReportsStackAsNewOnRetry(int eventCount)
    {
        // Arrange
        TimeProvider.SetUtcNow(TimeProvider.GetUtcNow());
        await ReportNewEventsAsync();
        using var handler = FailFirstSave();
        await EnqueueEventPostAsync(Enumerable.Range(1, eventCount).Select(number => GenerateLogEvent($"reference-{number}")).ToList());

        // Act
        await _job.RunAsync(TestCancellationToken);
        await AdvanceUntilPostIsRequeuedAsync();
        await _job.RunUntilEmptyAsync(TestCancellationToken);
        await _stackService.SaveStackUsagesAsync(cancellationToken: TestCancellationToken);
        await RefreshDataAsync();
        var savedEvents = (await _eventRepository.GetAllAsync()).Documents;
        var stacks = (await _stackRepository.GetAllAsync()).Documents;
        var newNotifications = (await DequeueNotificationsAsync()).Where(n => n.IsNew).ToList();

        // Assert
        Assert.Equal(eventCount, savedEvents.Count);
        Assert.Equal(eventCount, Assert.Single(stacks).TotalOccurrences);
        var firstOccurrence = Assert.Single(savedEvents, ev => ev.IsFirstOccurrence);
        Assert.Equal(firstOccurrence.Id, Assert.Single(newNotifications).EventId);
    }

    [Theory]
    [InlineData("Production", "Production", "second")]
    [InlineData("Production", "dev", "first")]
    [InlineData("dev", "Production", "second")]
    [InlineData("dev", "dev", "third")]
    public async Task RunAsync_OtherEventsArriveBeforeRetryOfFirstEvent_ReportsStackAsNewOnce(string firstEnvironment, string secondEnvironment, string expectedNewMessage)
    {
        // Arrange
        TimeProvider.SetUtcNow(TimeProvider.GetUtcNow());
        await ReportNewEventsAsync(new ProjectEnvironment { Name = "dev", Notify = false });
        using var handler = FailFirstSave();
        var utcNow = TimeProvider.GetUtcNow();
        var first = GenerateLogEvent(null, "first", utcNow.AddMinutes(-3));
        first.Environment = firstEnvironment;
        var second = GenerateLogEvent(null, "second", utcNow.AddMinutes(-1));
        second.Environment = secondEnvironment;
        var third = GenerateLogEvent(null, "third", utcNow.AddMinutes(-2));
        third.Environment = "Production";

        // Act
        await EnqueueEventPostAsync(first);
        await _job.RunAsync(TestCancellationToken);
        await EnqueueEventPostAsync(second);
        await _job.RunAsync(TestCancellationToken);
        // The retry runs much later, so it finds the stack.
        await RefreshDataAsync();
        await AdvanceUntilPostIsRequeuedAsync();
        await _job.RunAsync(TestCancellationToken);
        await EnqueueEventPostAsync(third);
        await _job.RunAsync(TestCancellationToken);
        await _stackService.SaveStackUsagesAsync(cancellationToken: TestCancellationToken);
        await RefreshDataAsync();
        var savedEvents = (await _eventRepository.GetAllAsync()).Documents;
        var stacks = (await _stackRepository.GetAllAsync()).Documents;
        var newNotifications = (await DequeueNotificationsAsync()).Where(n => n.IsNew).ToList();

        // Assert
        Assert.Equal(3, savedEvents.Count);
        Assert.Single(savedEvents, ev => ev.IsFirstOccurrence);
        var stack = Assert.Single(stacks);
        Assert.Equal(3, stack.TotalOccurrences);
        Assert.Equal(first.Date.UtcDateTime, stack.FirstOccurrence, TimeSpan.FromMilliseconds(1));
        Assert.Equal(second.Date.UtcDateTime, stack.LastOccurrence, TimeSpan.FromMilliseconds(1));
        string newEventId = Assert.Single(newNotifications).EventId;
        Assert.Equal(expectedNewMessage, Assert.Single(savedEvents, ev => String.Equals(ev.Id, newEventId, StringComparison.Ordinal)).Message);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(1)]
    public async Task RunAsync_ElasticsearchRejectsFirstEventOfNewStack_ReportsStackAsNewWithNextEvent(int rejectedMinutesAgo)
    {
        // Arrange
        // The queue redelivers a rejected event after a delay. Freeze time so that does not happen during another test.
        TimeProvider.SetUtcNow(TimeProvider.GetUtcNow());
        await ReportNewEventsAsync();
        using var handler = _eventRepository.DocumentsAdding.AddSyncHandler((_, args) =>
        {
            // The version is mapped as text, so Elasticsearch rejects an object but saves the other events.
            foreach (var ev in args.Documents.Where(ev => String.Equals(ev.Message, "rejected", StringComparison.Ordinal)))
                ev.Data = new DataDictionary { [Event.KnownDataKeys.Version] = new Dictionary<string, object> { ["major"] = 1 } };
        });
        var utcNow = TimeProvider.GetUtcNow();
        var second = GenerateLogEvent(null, "second", utcNow.AddMinutes(-3));
        second.Data = new DataDictionary { [Event.KnownDataKeys.Error] = new Error { Type = "TestException", Message = "Test" }, ["plan"] = "gold" };
        var third = GenerateLogEvent(null, "third", utcNow.AddMinutes(-2));
        await EnqueueEventPostAsync([GenerateLogEvent(null, "rejected", utcNow.AddMinutes(-rejectedMinutesAgo)), second, third]);

        // Act
        await _job.RunUntilEmptyAsync(TestCancellationToken);
        await _stackService.SaveStackUsagesAsync(cancellationToken: TestCancellationToken);
        await RefreshDataAsync();
        var savedEvents = (await _eventRepository.GetAllAsync()).Documents;
        var stacks = (await _stackRepository.GetAllAsync()).Documents;
        var searchResults = await _eventRepository.FindAsync(q => q.FilterExpression("error.type:TestException data.plan:gold"));
        var newNotifications = (await DequeueNotificationsAsync()).Where(n => n.IsNew).ToList();

        // Assert
        Assert.Equal(2, savedEvents.Count);
        var stack = Assert.Single(stacks);
        Assert.Equal(2, stack.TotalOccurrences);
        Assert.Equal(second.Date.UtcDateTime, stack.FirstOccurrence, TimeSpan.FromMilliseconds(1));
        Assert.Equal(third.Date.UtcDateTime, stack.LastOccurrence, TimeSpan.FromMilliseconds(1));
        var firstOccurrence = Assert.Single(savedEvents, ev => ev.IsFirstOccurrence);
        Assert.Equal("second", firstOccurrence.Message);
        // Elasticsearch adds a root error field for searches. It must not end up in the data of the event.
        Assert.NotNull(firstOccurrence.Data);
        Assert.Contains(Event.KnownDataKeys.Error, firstOccurrence.Data.Keys);
        Assert.DoesNotContain("error", firstOccurrence.Data.Keys);
        Assert.Equal(firstOccurrence.Id, Assert.Single(searchResults.Documents).Id);
        Assert.Equal(firstOccurrence.Id, Assert.Single(newNotifications).EventId);
    }

    [Fact]
    public async Task RunAsync_BatchThrowsAfterStackIsCreated_ReportsStackAsNewWithRetriedEvent()
    {
        // Arrange
        // The queue redelivers the failing event after a delay. Freeze time so that does not happen during another test.
        TimeProvider.SetUtcNow(TimeProvider.GetUtcNow());
        await ReportNewEventsAsync();
        var invalid = GenerateLogEvent("invalid-event");
        // The stack for this event fails validation, which fails the whole batch.
        invalid.Type = new string('a', 101);
        await EnqueueEventPostAsync([GenerateLogEvent("reference-1"), GenerateLogEvent("reference-1", "duplicate"), invalid]);

        // Act
        await _job.RunUntilEmptyAsync(TestCancellationToken);
        await _stackService.SaveStackUsagesAsync(cancellationToken: TestCancellationToken);
        await RefreshDataAsync();
        var savedEvents = (await _eventRepository.GetAllAsync()).Documents;
        var stacks = (await _stackRepository.GetAllAsync()).Documents;
        var newNotifications = (await DequeueNotificationsAsync()).Where(n => n.IsNew).ToList();

        // Assert
        var savedEvent = Assert.Single(savedEvents);
        Assert.Equal("reference-1", savedEvent.Message);
        Assert.True(savedEvent.IsFirstOccurrence);
        Assert.Equal(1, Assert.Single(stacks).TotalOccurrences);
        Assert.Equal(savedEvent.Id, Assert.Single(newNotifications).EventId);
    }

    private sealed class InterceptedLookupEventRepository(ExceptionlessElasticConfiguration configuration, AppOptions options, MiniValidationValidator validator, Func<Task> beforeLookup)
        : EventRepository(configuration, options, validator)
    {
        public bool IsLookupAttempted { get; private set; }

        public override async Task<IReadOnlyCollection<PersistentEvent>> GetByIdsAsync(Ids ids, ICommandOptions? options)
        {
            IsLookupAttempted = true;
            await beforeLookup();
            return await base.GetByIdsAsync(ids, options);
        }
    }

    private sealed class FailingPipeline(IServiceProvider services, AppOptions options, ILoggerFactory loggerFactory)
        : EventPipeline(services, options, loggerFactory)
    {
        protected override IList<Type> GetActionTypes() => [];

        public override Task<ICollection<EventContext>> RunAsync(ICollection<EventContext> contexts)
        {
            foreach (var context in contexts)
                context.SetError("Simulated transient batch failure", new InvalidOperationException("Retry this event"));

            return Task.FromResult(contexts);
        }
    }

    [Fact]
    public async Task CanRunJobWithMassiveEventAsync()
    {
        var ev = GenerateEvent();
        ev.Data ??= new DataDictionary();

        for (int i = 1; i < 100; i++)
            ev.Data[$"{i}MB"] = new string('0', 1024 * 1000);

        Assert.NotNull(await EnqueueEventPostAsync(ev));
        Assert.Equal(1, (await _eventQueue.GetQueueStatsAsync()).Enqueued);
        var files = await _storage.GetFileListAsync(cancellationToken: TestCancellationToken);
        Assert.Single(files);

        var result = await _job.RunAsync(TestCancellationToken);
        Assert.False(result.IsSuccess);

        var stats = await _eventQueue.GetQueueStatsAsync();
        Assert.Equal(1, stats.Dequeued);
        Assert.Equal(1, stats.Completed);

        files = await _storage.GetFileListAsync(cancellationToken: TestCancellationToken);
        Assert.Empty(files);
    }

    [Theory]
    [InlineData(2_000_000, true, 1, 0, new double[] { 2_000_000 })]
    [InlineData(2_000_001, false, 0, 1, new double[0])]
    public async Task RunAsync_CompressedPostAtUncompressedLimit_OnlyRejectsLargerPost(int uncompressedSize, bool expectedSuccess, int expectedEvents, int expectedTooBig, double[] expectedRecordedSizes)
    {
        // Arrange
        byte[] payload = Encoding.UTF8.GetBytes("""{"type":"log","message":"padded"}""".PadRight(uncompressedSize));
        await EnqueuePayloadAsync(payload.Compress());

        // The instrument is shared, so ignore posts that other test classes process at the same time.
        var isThisTest = new AsyncLocal<bool> { Value = true };
        var uncompressedSizes = new List<double>();
        using var listener = new MeterListener();
        listener.SetMeasurementEventCallback<double>((_, size, _, _) =>
        {
            if (isThisTest.Value)
                uncompressedSizes.Add(size);
        });
        listener.EnableMeasurementEvents(AppDiagnostics.PostsUncompressedSize);

        // Act
        var result = await _job.RunAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        Assert.Equal(expectedSuccess, result.IsSuccess);
        Assert.Equal(expectedEvents, await _eventRepository.CountAsync());
        Assert.Equal(expectedRecordedSizes, uncompressedSizes);
        var usage = await _usageService.GetUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId);
        Assert.Equal(expectedTooBig, usage.CurrentUsage.TooBig);
        Assert.Equal(1, (await _eventQueue.GetQueueStatsAsync()).Completed);
        Assert.Empty(await _storage.GetFileListAsync(cancellationToken: TestCancellationToken));
    }

    [Fact]
    public async Task RunAsync_CorruptCompressedPost_CompletesWithoutSavingEvent()
    {
        // Arrange
        await EnqueuePayloadAsync("not compressed"u8.ToArray());

        // Act
        var result = await _job.RunAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        Assert.False(result.IsSuccess);
        Assert.Equal(0, await _eventRepository.CountAsync());
        var usage = await _usageService.GetUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId);
        Assert.Equal(0, usage.CurrentUsage.TooBig);
        Assert.Equal(1, (await _eventQueue.GetQueueStatsAsync()).Completed);
        Assert.Empty(await _storage.GetFileListAsync(cancellationToken: TestCancellationToken));
    }

    [Fact]
    public async Task RunAsync_MissingPayload_AbandonsPost()
    {
        // Arrange
        await EnqueueEventPostAsync(GenerateEvent());
        await _storage.DeleteFilesAsync(await _storage.GetFileListAsync(cancellationToken: TestCancellationToken));

        // Act
        var result = await _job.RunAsync(TestCancellationToken);
        var stats = await _eventQueue.GetQueueStatsAsync();

        // Assert
        Assert.False(result.IsSuccess);
        Assert.Equal((1, 1, 1), (stats.Enqueued, stats.Dequeued, stats.Abandoned));
    }

    [Theory]
    [InlineData("""[{"type":"log"}]""", TestConstants.OrganizationId, "000000000000000000000000")]
    [InlineData("""[{"type":"log"}]""", "000000000000000000000000", TestConstants.ProjectId)]
    [InlineData("\n", TestConstants.OrganizationId, TestConstants.ProjectId)]
    public async Task RunAsync_PostWithoutProjectOrganizationOrEvents_CompletesPost(string payload, string organizationId, string projectId)
    {
        // Arrange
        await EnqueuePayloadAsync(Encoding.UTF8.GetBytes(payload), contentEncoding: null, organizationId, projectId);

        // Act
        var result = await _job.RunAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(0, await _eventRepository.CountAsync());
        Assert.Equal(1, (await _eventQueue.GetQueueStatsAsync()).Completed);
        Assert.Empty(await _storage.GetFileListAsync(cancellationToken: TestCancellationToken));
    }

    [Theory]
    [InlineData(1, "000000000000000000000000")] // Over the limit, but the organization that would be charged is gone.
    [InlineData(1025, TestConstants.OrganizationId)] // Over the limit for the stored file, so the post isn't read at all.
    public async Task RunAsync_UncompressedPostOverLimit_CompletesWithoutSavingEvent(int bytesOverLimit, string organizationId)
    {
        // Arrange
        byte[] payload = Encoding.UTF8.GetBytes("""{"type":"log"}""".PadRight((int)_options.MaximumEventPostSize + bytesOverLimit));
        await EnqueuePayloadAsync(payload, contentEncoding: null, organizationId);

        // Act
        var result = await _job.RunAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        Assert.False(result.IsSuccess);
        Assert.Equal(0, await _eventRepository.CountAsync());
        Assert.Equal(1, (await _eventQueue.GetQueueStatsAsync()).Completed);
    }

    [Fact]
    public async Task RunAsync_OrganizationOverPlanLimit_BlocksEvents()
    {
        // Arrange
        var organization = await _organizationRepository.GetByIdAsync(TestConstants.OrganizationId);
        await _usageService.IncrementTotalAsync(TestConstants.OrganizationId, TestConstants.ProjectId, organization!.MaxEventsPerMonth);
        await EnqueueEventPostAsync([GenerateEvent(type: Event.KnownTypes.Log), GenerateEvent(type: Event.KnownTypes.Log)]);

        // Act
        var result = await _job.RunAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(0, await _eventRepository.CountAsync());
        Assert.Equal(1, (await _eventQueue.GetQueueStatsAsync()).Completed);
        var usage = await _usageService.GetUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId);
        Assert.Equal(2, usage.CurrentUsage.Blocked);
    }

    [Fact]
    public async Task RunAsync_CancelledWhileReadingPost_AbandonsPost()
    {
        // Arrange
        await EnqueueEventPostAsync(GenerateEvent(type: Event.KnownTypes.Log));
        using var cancellationTokenSource = new CancellationTokenSource();
        var storage = new Mock<IFileStorage>();
        storage.Setup(s => s.GetFileStreamAsync(It.IsAny<string>(), It.IsAny<StreamMode>(), It.IsAny<CancellationToken>()))
            .Returns(async (string path, StreamMode mode, CancellationToken cancellationToken) =>
            {
                await cancellationTokenSource.CancelAsync();
                return await _storage.GetFileStreamAsync(path, mode, cancellationToken);
            });
        var services = GetService<IServiceProvider>();
        var job = ActivatorUtilities.CreateInstance<EventPostsJob>(services, new EventPostService(_eventQueue, storage.Object, TimeProvider, Log));

        // Act
        var result = await job.RunAsync(cancellationTokenSource.Token);
        await RefreshDataAsync();

        // Assert
        Assert.True(result.IsCancelled);
        Assert.Equal(0, await _eventRepository.CountAsync());
        Assert.Equal(1, (await _eventQueue.GetQueueStatsAsync()).Abandoned);
    }

    [Theory]
    [InlineData(true, 2, 1, 1, 0)] // Invalid events fail again, so they are not retried.
    [InlineData(false, 2, 3, 1, 0)] // Each event is queued again on its own.
    [InlineData(false, 1, 1, 0, 1)] // The queue retries the post.
    public async Task RunAsync_PipelineThrows_RetriesEventsThatCanSucceed(bool isInvalid, int eventCount, int expectedEnqueued, int expectedCompleted, int expectedAbandoned)
    {
        // Arrange
        await EnqueueEventPostAsync(Enumerable.Range(0, eventCount).Select(_ => GenerateEvent(type: Event.KnownTypes.Log)).ToList());
        var services = GetService<IServiceProvider>();
        Exception exception = isInvalid ? new ArgumentException("Simulated invalid events") : new InvalidOperationException("Simulated failure");
        var job = ActivatorUtilities.CreateInstance<EventPostsJob>(services, new ThrowingPipeline(services, _options, Log, exception));

        // Act
        var result = await job.RunAsync(TestCancellationToken);
        var stats = await _eventQueue.GetQueueStatsAsync();

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal((expectedEnqueued, expectedCompleted, expectedAbandoned), (stats.Enqueued, stats.Completed, stats.Abandoned));
    }

    private sealed class ThrowingPipeline(IServiceProvider services, AppOptions options, ILoggerFactory loggerFactory, Exception exception)
        : EventPipeline(services, options, loggerFactory)
    {
        public override Task<ICollection<EventContext>> RunAsync(ICollection<EventContext> contexts) => throw exception;
    }

    [Fact]
    public async Task RunAsync_SavingEventsFails_QueuesEachEventAgain()
    {
        // Arrange
        await EnqueueEventPostAsync([GenerateEvent(type: Event.KnownTypes.Log), GenerateEvent(type: Event.KnownTypes.Log)]);
        using var handler = _eventRepository.DocumentsAdding.AddSyncHandler((_, _) => throw new InvalidOperationException("Simulated failure"));

        // Act
        var result = await _job.RunAsync(TestCancellationToken);
        var stats = await _eventQueue.GetQueueStatsAsync();

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal((3, 1, 0), (stats.Enqueued, stats.Completed, stats.Abandoned));
    }

    [Fact]
    public async Task RunAsync_NewStackIsLocked_SavesEveryEventOnceAfterLockIsReleased()
    {
        // Arrange
        await EnqueueEventPostAsync([GenerateEvent(type: Event.KnownTypes.Log, source: "unlocked"), GenerateEvent(type: Event.KnownTypes.Log, source: "locked")]);
        string signatureHash = new[] { Event.KnownTypes.Log, "locked" }.ToSHA1();
        var lockProvider = GetService<ILockProvider>();
        await using var stackLock = await lockProvider.AcquireAsync(AssignToStackAction.GetNewStackLockKey(TestConstants.ProjectId, signatureHash), TimeSpan.FromMinutes(1), cancellationToken: TestCancellationToken);

        // Act
        await _job.RunAsync(TestCancellationToken);
        var lockedStats = await _eventQueue.GetQueueStatsAsync();
        await stackLock.ReleaseAsync();
        await _job.RunUntilEmptyAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        Assert.True(lockedStats.Queued > 0);
        var events = await _eventRepository.GetAllAsync();
        Assert.Equal(["locked", "unlocked"], events.Documents.Select(e => e.Source).Order(StringComparer.Ordinal));
        var stacks = await _stackRepository.GetAllAsync();
        Assert.Equal(2, stacks.Total);
        Assert.Contains(stacks.Documents, s => String.Equals(s.SignatureHash, signatureHash, StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunAsync_RetryCannotBeQueued_CompletesPost()
    {
        // Arrange
        await EnqueueEventPostAsync([GenerateEvent(type: Event.KnownTypes.Log), GenerateEvent(type: Event.KnownTypes.Log)]);
        var services = GetService<IServiceProvider>();
        var failingJob = ActivatorUtilities.CreateInstance<EventPostsJob>(services, new FailingPipeline(services, _options, Log));
        using var handler = _eventQueue.Enqueuing.AddSyncHandler((_, _) => throw new InvalidOperationException("Simulated failure"));

        // Act
        var result = await failingJob.RunAsync(TestCancellationToken);
        var stats = await _eventQueue.GetQueueStatsAsync();

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal((1, 1, 0), (stats.Enqueued, stats.Completed, stats.Abandoned));
    }

    [Fact]
    public async Task RunAsync_DuplicateReferenceId_SavesFirstEventOnly()
    {
        // Arrange
        var first = GenerateEvent(type: Event.KnownTypes.Log);
        first.ReferenceId = "duplicate-reference";
        first.Message = "first";
        var second = GenerateEvent(type: Event.KnownTypes.Log);
        second.ReferenceId = first.ReferenceId;
        second.Message = "second";
        await EnqueueEventPostAsync(first);
        await EnqueueEventPostAsync(second);

        // Act
        await _job.RunUntilEmptyAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        Assert.Equal("first", Assert.Single((await _eventRepository.GetAllAsync()).Documents).Message);
    }

    [Fact]
    public async Task RunAsync_InvalidEventForExistingStack_IsNotRetried()
    {
        // Arrange
        var valid = GenerateEvent(type: Event.KnownTypes.Log);
        valid.SetManualStackingKey("manual");
        await EnqueueEventPostAsync(valid);
        await _job.RunAsync(TestCancellationToken);
        // The stack exists, so this event is first validated when it is saved.
        var invalid = GenerateEvent(type: new string('a', 101));
        invalid.SetManualStackingKey("manual");
        await EnqueueEventPostAsync(invalid);

        // Act
        await _job.RunAsync(TestCancellationToken);
        var stats = await _eventQueue.GetQueueStatsAsync();
        await RefreshDataAsync();

        // Assert
        Assert.Equal((2, 2, 0), (stats.Enqueued, stats.Completed, stats.Abandoned));
        Assert.Equal(1, await _eventRepository.CountAsync());
    }

    [Fact]
    public async Task RunAsync_EventWithId_UsesIdAsReferenceId()
    {
        // Arrange
        const string submittedId = "000000000000000000000001";
        var ev = GenerateEvent(type: Event.KnownTypes.Log);
        ev.Id = submittedId;
        ev.ReferenceId = null;
        await EnqueueEventPostAsync(ev);

        // Act
        await _job.RunAsync(TestCancellationToken);
        await RefreshDataAsync();
        var savedEvents = (await _eventRepository.GetAllAsync()).Documents;

        // Assert
        var saved = Assert.Single(savedEvents);
        Assert.Equal(submittedId, saved.ReferenceId);
        Assert.NotEqual(submittedId, saved.Id);
    }

    private async Task CreateDataAsync(BillingPlan? plan = null)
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

            await _organizationRepository.AddAsync(organization, o => o.Cache().ImmediateConsistency());
        }

        await _projectRepository.AddAsync(_projectData.GenerateSampleProjects(), o => o.Cache().ImmediateConsistency());

        foreach (var user in _userData.GenerateSampleUsers())
        {
            if (user.Id == TestConstants.UserId)
            {
                user.OrganizationIds.Add(TestConstants.OrganizationId2);
                user.OrganizationIds.Add(TestConstants.OrganizationId3);
            }

            if (!user.IsEmailAddressVerified)
                user.ResetVerifyEmailAddressTokenAndExpiration(TimeProvider);

            await _userRepository.AddAsync(user, o => o.Cache().ImmediateConsistency());
        }
    }

    private Task<string?> EnqueueEventPostAsync(PersistentEvent ev)
    {
        return EnqueueEventPostAsync([ev]);
    }

    private Task<string?> EnqueueEventPostAsync(List<PersistentEvent> ev)
    {
        return EnqueuePayloadAsync(_serializer.SerializeToBytes(ev).Compress());
    }

    private Task<string?> EnqueuePayloadAsync(byte[] payload, string? contentEncoding = "gzip", string organizationId = TestConstants.OrganizationId, string projectId = TestConstants.ProjectId)
    {
        var eventPostInfo = new EventPost(_options.EnableArchive)
        {
            OrganizationId = organizationId,
            ProjectId = projectId,
            ApiVersion = 2,
            CharSet = "utf-8",
            ContentEncoding = contentEncoding,
            MediaType = "application/json",
            UserAgent = "exceptionless-test",
        };

        return _eventPostService.EnqueueAsync(eventPostInfo, new MemoryStream(payload));
    }

    private IDisposable FailFirstSave()
    {
        bool hasFailed = false;
        return _eventRepository.DocumentsAdding.AddSyncHandler((_, _) =>
        {
            if (hasFailed)
                return;

            hasFailed = true;
            throw new InvalidOperationException("Simulated save failure");
        });
    }

    private async Task AdvanceUntilPostIsRequeuedAsync()
    {
        // The queue starts the retry delay on a background task, so the clock can advance before the delay is registered.
        // Within the timeout the clock moves less than 7 hours, so reference ids, which are kept for a day, do not expire.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestCancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        while ((await _eventQueue.GetQueueStatsAsync()).Queued is 0)
        {
            TimeProvider.Advance(TimeSpan.FromMinutes(1));
            await Task.Delay(TimeSpan.FromMilliseconds(25), timeout.Token);
        }
    }

    private async Task ReportNewEventsAsync(params ProjectEnvironment[] environments)
    {
        var project = await _projectRepository.GetByIdAsync(TestConstants.ProjectId);
        project!.Environments = [.. environments];
        project.NotificationSettings[TestConstants.UserId] = new NotificationSettings { ReportNewEvents = true };
        await _projectRepository.SaveAsync(project, o => o.Cache().ImmediateConsistency());
    }

    private async Task<List<EventNotification>> DequeueNotificationsAsync()
    {
        var notifications = new List<EventNotification>();
        while (await _notificationQueue.DequeueAsync(TimeSpan.Zero) is { } entry)
        {
            notifications.Add(entry.Value);
            await entry.CompleteAsync();
        }

        return notifications;
    }

    private PersistentEvent GenerateLogEvent(string? referenceId, string? message = null, DateTimeOffset? occurrenceDate = null)
    {
        var ev = GenerateEvent(occurrenceDate, type: Event.KnownTypes.Log, source: "test");
        ev.ReferenceId = referenceId;
        ev.Message = message ?? referenceId;
        return ev;
    }

    private PersistentEvent GenerateEvent(DateTimeOffset? occurrenceDate = null, string? userIdentity = null, string? type = null, string? source = null, string? sessionId = null)
    {
        occurrenceDate ??= DateTimeOffset.Now;
        return _eventData.GenerateEvent(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, generateTags: false, generateData: false, occurrenceDate: occurrenceDate, userIdentity: userIdentity, type: type, source: source, sessionId: sessionId);
    }
}
