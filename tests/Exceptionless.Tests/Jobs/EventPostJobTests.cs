using Exceptionless.Core;
using Exceptionless.Core.Billing;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Jobs;
using Exceptionless.Core.Messaging.Models;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Billing;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Tests.Utility;
using Foundatio.Messaging;
using Foundatio.Queues;
using Foundatio.Repositories;
using Foundatio.Serializer;
using Foundatio.Storage;
using Moq;
using Xunit;
using DataDictionary = Exceptionless.Core.Models.DataDictionary;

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
    private readonly BillingManager _billingManager;
    private readonly BillingPlans _plans;
    private readonly AppOptions _options;

    public EventPostJobTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _job = GetService<EventPostsJob>();
        _eventQueue = GetService<IQueue<EventPost>>();
        _storage = GetService<IFileStorage>();
        _eventPostService = new EventPostService(_eventQueue, _storage, TimeProvider, Log);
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
    public async Task RunAsync_ConcurrentPostsOverProjectLimit_SavesExactlyTheLimit()
    {
        // Arrange
        await SetProjectEventLimitAsync(23);
        for (int i = 0; i < 12; i++)
            await EnqueueEventPostAsync(Enumerable.Range(0, 5).Select(_ => GenerateEvent(type: Event.KnownTypes.Log)).ToList());

        var services = GetService<IServiceProvider>();
        var jobs = Enumerable.Range(0, 4).Select(_ => ActivatorUtilities.CreateInstance<EventPostsJob>(services)).ToArray();

        // Act
        var results = await Task.WhenAll(jobs.Select(async job => new[]
        {
            await job.RunAsync(TestCancellationToken),
            await job.RunAsync(TestCancellationToken),
            await job.RunAsync(TestCancellationToken)
        }));
        await RefreshDataAsync();

        // Assert
        Assert.All(results.SelectMany(r => r), result => Assert.True(result.IsSuccess));
        Assert.Equal(23, await _eventRepository.CountAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_BatchFailsAtProjectLimit_SavesTheLimitAndBlocksTheRest(bool throwException)
    {
        // Arrange
        await SetProjectEventLimitAsync(2);
        await EnqueueEventPostAsync(Enumerable.Range(0, 3).Select(_ => GenerateEvent(type: Event.KnownTypes.Log)).ToList());

        var services = GetService<IServiceProvider>();
        var failingPipeline = new FailingPipeline(services, _options, Log) { ThrowException = throwException };
        var failingJob = ActivatorUtilities.CreateInstance<EventPostsJob>(services, failingPipeline);

        // Act
        await failingJob.RunAsync(TestCancellationToken);
        await _job.RunAsync(TestCancellationToken);
        await _job.RunAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        Assert.Equal(2, await _eventRepository.CountAsync());
        var usage = await _usageService.GetUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId);
        Assert.Equal(2, usage.CurrentUsage.Total);
        Assert.Equal(1, usage.CurrentUsage.Blocked);
    }

    [Fact]
    public async Task RunAsync_RecordingUsageFails_DoesNotSaveEventsTwice()
    {
        // Arrange
        var organization = await _organizationRepository.GetByIdAsync(TestConstants.OrganizationId);
        Assert.NotNull(organization);
        organization.MaxEventsPerMonth = 2;
        await _organizationRepository.SaveAsync(organization, o => o.Cache().ImmediateConsistency());
        await EnqueueEventPostAsync([GenerateEvent(type: Event.KnownTypes.Log), GenerateEvent(type: Event.KnownTypes.Log)]);

        var publisher = new Mock<IMessagePublisher>();
        publisher.Setup(p => p.PublishAsync(typeof(PlanOverage), It.IsAny<object>(), It.IsAny<MessageOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Simulated plan overage publish failure"));
        var services = GetService<IServiceProvider>();
        var usageService = ActivatorUtilities.CreateInstance<UsageService>(services, publisher.Object);
        var job = ActivatorUtilities.CreateInstance<EventPostsJob>(services, usageService);

        // Act
        await job.RunAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        publisher.VerifyAll();
        Assert.Equal(2, await _eventRepository.CountAsync());
        var stats = await _eventQueue.GetQueueStatsAsync();
        Assert.Equal(1, stats.Enqueued);
        Assert.Equal(1, stats.Completed);
    }

    [Fact]
    public async Task RunAsync_NoisyProjectWithSampling_LeavesEventsForOtherProjects()
    {
        // Arrange
        int windowEventLimit = await EnableEventSamplingAsync();
        for (int i = 0; i < 10; i++)
            await EnqueueEventPostAsync(GenerateLogEvents(40));

        await _projectRepository.AddAsync(_projectData.GenerateProject(id: TestConstants.ProjectIdWithNoRoles, organizationId: TestConstants.OrganizationId), o => o.Cache().ImmediateConsistency());
        await _eventPostService.EnqueueAsync(new EventPost(false)
        {
            OrganizationId = TestConstants.OrganizationId,
            ProjectId = TestConstants.ProjectIdWithNoRoles,
            ApiVersion = 2,
            CharSet = "utf-8",
            MediaType = "application/json"
        }, new MemoryStream(_serializer.SerializeToBytes(GenerateLogEvents(4))), TestCancellationToken);

        // Act
        for (int i = 0; i < 11; i++)
            await _job.RunAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        var noisyUsage = (await _usageService.GetUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId)).CurrentUsage;
        var otherUsage = (await _usageService.GetUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectIdWithNoRoles)).CurrentUsage;
        Assert.InRange(noisyUsage.Total, windowEventLimit / 2, windowEventLimit * 3 / 4);
        Assert.Equal(400, noisyUsage.Total + noisyUsage.Blocked);
        Assert.Equal(4, otherUsage.Total);
        Assert.Equal(noisyUsage.Total + otherUsage.Total, await _eventRepository.CountAsync());
    }

    [Fact]
    public async Task RunAsync_SpikeOfNewStacksWithSampling_StoresEventsUntilOrganizationIsThrottled()
    {
        // Arrange
        int windowEventLimit = await EnableEventSamplingAsync();
        for (int i = 0; i < 3; i++)
            await EnqueueEventPostAsync(Enumerable.Range(0, windowEventLimit / 2).Select(index => GenerateEvent(TimeProvider.GetUtcNow(), type: Event.KnownTypes.Log, source: $"new-{i}-{index}")).ToList());

        // Act
        for (int i = 0; i < 3; i++)
            await _job.RunAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        Assert.Equal(windowEventLimit, await _eventRepository.CountAsync());
        Assert.Equal(windowEventLimit, await _stackRepository.CountAsync());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public async Task RunAsync_EventsFailBeforeWindowIsUsed_SavesEveryRetriedEvent(int eventCount)
    {
        // Arrange
        await EnableEventSamplingAsync();
        await EnqueueEventPostAsync(GenerateLogEvents(1));
        await _job.RunAsync(TestCancellationToken);
        await EnqueueEventPostAsync(GenerateLogEvents(eventCount));
        var services = GetService<IServiceProvider>();
        var failingJob = ActivatorUtilities.CreateInstance<EventPostsJob>(services, new FailingPipeline(services, _options, Log));

        // Act
        await failingJob.RunAsync(TestCancellationToken);
        for (int i = 0; i < 100 && (await _eventQueue.GetQueueStatsAsync()).Queued < eventCount; i++)
        {
            // The queue schedules a redelivery in the background, so it may not have started to wait yet.
            TimeProvider.Advance(TimeSpan.FromMinutes(1));
            await Task.Delay(50, TestCancellationToken);
        }

        await UseUpSampleAsync();
        for (int i = 0; i < eventCount; i++)
            await _job.RunAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        Assert.Equal(1 + eventCount, await _eventRepository.CountAsync());
    }

    [Fact]
    public async Task RunAsync_SampledEventsAtProjectLimit_LeavesTheLimitToStoredEvents()
    {
        // Arrange
        await EnableEventSamplingAsync();
        await SetProjectEventLimitAsync(3);
        await EnqueueEventPostAsync(GenerateLogEvents(1));
        await _job.RunAsync(TestCancellationToken);
        await UseUpSampleAsync();
        await EnqueueEventPostAsync(GenerateLogEvents(5));
        var criticalEvents = GenerateLogEvents(5);
        criticalEvents.ForEach(ev => ev.MarkAsCritical());
        await EnqueueEventPostAsync(criticalEvents);

        // Act
        await _job.RunAsync(TestCancellationToken);
        await _job.RunAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        Assert.Equal(3, await _eventRepository.CountAsync());
        var usage = await _usageService.GetUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId);
        Assert.Equal(3, usage.CurrentUsage.Total);
        Assert.Equal(8, usage.CurrentUsage.Blocked);
    }

    private Task SetProjectEventLimitAsync(int maxEventsPerMonth)
    {
        return UpdateProjectAsync(project => project.MaxEventsPerMonth = maxEventsPerMonth);
    }

    /// <summary>
    /// Enables sampling early in a month, because throttling is off on its last day. Returns the event limit of the current window.
    /// </summary>
    private async Task<int> EnableEventSamplingAsync()
    {
        TimeProvider.SetUtcNow(DateTime.UtcNow.StartOfMonth());
        await UpdateProjectAsync(project => project.EventSamplingEnabled = true);
        var organization = await _organizationRepository.GetByIdAsync(TestConstants.OrganizationId);
        Assert.NotNull(organization);
        var bucket = _usageService.GetThrottledBucket(organization);
        Assert.NotNull(bucket);
        return bucket.Value.EventLimit;
    }

    /// <summary>
    /// Makes sampling block every further event of the project that is not important, without storing any events.
    /// </summary>
    private async Task UseUpSampleAsync()
    {
        var organization = await _organizationRepository.GetByIdAsync(TestConstants.OrganizationId);
        var project = await _projectRepository.GetByIdAsync(TestConstants.ProjectId);
        Assert.NotNull(organization);
        Assert.NotNull(project);
        await GetService<SampleEventsAction>().ProcessBatchAsync(GenerateLogEvents(5000).Select(ev => new EventContext(ev, organization, project, new EventPost(false))).ToList());
    }

    private async Task UpdateProjectAsync(Action<Project> update)
    {
        var project = await _projectRepository.GetByIdAsync(TestConstants.ProjectId);
        Assert.NotNull(project);
        update(project);
        await _projectRepository.SaveAsync(project, o => o.Cache().ImmediateConsistency());
    }

    private List<PersistentEvent> GenerateLogEvents(int count)
    {
        return Enumerable.Range(0, count).Select(_ => GenerateEvent(TimeProvider.GetUtcNow(), type: Event.KnownTypes.Log, source: "spike")).ToList();
    }

    private sealed class FailingPipeline(IServiceProvider services, AppOptions options, ILoggerFactory loggerFactory)
        : EventPipeline(services, options, loggerFactory)
    {
        public bool ThrowException { get; init; }

        protected override IList<Type> GetActionTypes() => [];

        public override Task<ICollection<EventContext>> RunAsync(ICollection<EventContext> contexts)
        {
            if (ThrowException)
                throw new InvalidOperationException("Simulated pipeline failure");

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

    [Fact]
    public async Task CanRunJobWithNonExistingEventDataAsync()
    {
        var ev = GenerateEvent();
        Assert.NotNull(await EnqueueEventPostAsync(ev));
        Assert.Equal(1, (await _eventQueue.GetQueueStatsAsync()).Enqueued);

        await _storage.DeleteFilesAsync(await _storage.GetFileListAsync(cancellationToken: TestCancellationToken));

        var result = await _job.RunAsync(TestCancellationToken);
        Assert.False(result.IsSuccess);

        var stats = await _eventQueue.GetQueueStatsAsync();
        Assert.Equal(1, stats.Dequeued);
        Assert.Equal(1, stats.Abandoned);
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
        var first = ev.First();

        var eventPostInfo = new EventPost(_options.EnableArchive)
        {
            OrganizationId = first.OrganizationId,
            ProjectId = first.ProjectId,
            ApiVersion = 2,
            CharSet = "utf-8",
            ContentEncoding = "gzip",
            MediaType = "application/json",
            UserAgent = "exceptionless-test",
        };

        var stream = new MemoryStream(_serializer.SerializeToBytes(ev).Compress());
        return _eventPostService.EnqueueAsync(eventPostInfo, stream);
    }

    private PersistentEvent GenerateEvent(DateTimeOffset? occurrenceDate = null, string? userIdentity = null, string? type = null, string? source = null, string? sessionId = null)
    {
        occurrenceDate ??= DateTimeOffset.Now;
        return _eventData.GenerateEvent(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, generateTags: false, generateData: false, occurrenceDate: occurrenceDate, userIdentity: userIdentity, type: type, source: source, sessionId: sessionId);
    }
}
