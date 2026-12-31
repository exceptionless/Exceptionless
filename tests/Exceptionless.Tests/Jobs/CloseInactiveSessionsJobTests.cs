using Exceptionless.Core.Billing;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Jobs;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Billing;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Repositories;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Repositories;
using Foundatio.Resilience;
using Foundatio.Serializer;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;

namespace Exceptionless.Tests.Jobs;

public class CloseInactiveSessionsJobTests : IntegrationTestsBase
{
    private readonly CloseInactiveSessionsJob _job;
    private readonly ICacheClient _cache;
    private readonly OrganizationData _organizationData;
    private readonly IOrganizationRepository _organizationRepository;
    private readonly ProjectData _projectData;
    private readonly IProjectRepository _projectRepository;
    private readonly EventData _eventData;
    private readonly IEventRepository _eventRepository;
    private readonly UserData _userData;
    private readonly IUserRepository _userRepository;
    private readonly EventPipeline _pipeline;
    private readonly BillingManager _billingManager;
    private readonly BillingPlans _plans;

    public CloseInactiveSessionsJobTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _job = GetService<CloseInactiveSessionsJob>();
        _job.DefaultInactivePeriod = TimeSpan.FromMinutes(5); // The job is shared, so another test may have changed it.
        _cache = GetService<ICacheClient>();
        _organizationData = GetService<OrganizationData>();
        _organizationRepository = GetService<IOrganizationRepository>();
        _projectData = GetService<ProjectData>();
        _projectRepository = GetService<IProjectRepository>();
        _eventData = GetService<EventData>();
        _eventRepository = GetService<IEventRepository>();
        _userData = GetService<UserData>();
        _userRepository = GetService<IUserRepository>();
        _pipeline = GetService<EventPipeline>();
        _billingManager = GetService<BillingManager>();
        _plans = GetService<BillingPlans>();
    }

    protected override async Task ResetDataAsync()
    {
        await base.ResetDataAsync();
        await CreateDataAsync();
    }

    [Fact]
    public async Task CloseDuplicateIdentitySessions()
    {
        const string userId = "blake@exceptionless.io";
        var event1 = GenerateEvent(DateTimeOffset.Now.SubtractMinutes(5), userId);
        var event2 = GenerateEvent(DateTimeOffset.Now.SubtractMinutes(5), userId, sessionId: "123456789");

        var contexts = await _pipeline.RunAsync(new[] { event1, event2 }, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.True(contexts.All(c => !c.HasError));
        Assert.True(contexts.All(c => !c.IsCancelled));
        Assert.True(contexts.All(c => c.IsProcessed));

        await RefreshDataAsync();
        var events = await _eventRepository.GetAllAsync();
        Assert.Equal(4, events.Total);
        Assert.Equal(2, events.Documents.Where(e => !String.IsNullOrEmpty(e.GetSessionId())).Select(e => e.GetSessionId()).Distinct().Count());
        var sessionStarts = events.Documents.Where(e => e.IsSessionStart()).ToList();
        Assert.Equal(0, sessionStarts.Sum(e => e.Value));
        Assert.DoesNotContain(sessionStarts, e => e.HasSessionEndTime());

        var utcNow = DateTime.UtcNow;
        await _cache.SetAsync($"Project:{sessionStarts.First().ProjectId}:heartbeat:{userId.ToSHA1()}", utcNow.SubtractMinutes(1));

        _job.DefaultInactivePeriod = TimeSpan.FromMinutes(3);
        Assert.Equal(JobResult.Success, await _job.RunAsync(TestCancellationToken));
        await RefreshDataAsync();
        events = await _eventRepository.GetAllAsync();
        Assert.Equal(4, events.Total);

        sessionStarts = events.Documents.Where(e => e.IsSessionStart()).ToList();
        Assert.Equal(2, sessionStarts.Count);
        Assert.Equal(1, sessionStarts.Count(e => !e.HasSessionEndTime()));
        Assert.Equal(1, sessionStarts.Count(e => e.HasSessionEndTime()));
    }

    [Fact]
    public async Task RunAsync_WithSearchFields_KeepsClosedSessionSearchable()
    {
        // Arrange
        const string parentId = "parent-event";
        await CreateDataAsync(d => d.Event().TestProject().Type(Event.KnownTypes.Session).SessionId("inactive-session").Date(DateTimeOffset.UtcNow.SubtractMinutes(10))
            .Reference("parent", parentId).Mutate(e => e.Data!["plan"] = "enterprise"));

        // Act
        var result = await _job.RunAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        Assert.Equal(JobResult.Success, result);
        var results = await _eventRepository.FindAsync(q => q.FilterExpression($"ref.parent:{parentId} data.plan:enterprise"));
        var sessionStart = Assert.Single(results.Documents);
        Assert.True(sessionStart.HasSessionEndTime());
    }

    [Fact]
    public async Task RunAsync_WithoutOpenSessions_DoesNotSaveEvents()
    {
        // Arrange
        await CreateDataAsync(d => d.Event().TestProject().Type(Event.KnownTypes.Log).Date(DateTimeOffset.UtcNow.SubtractMinutes(10)));
        int savedEvents = 0;
        using var handler = _eventRepository.DocumentsSaved.AddHandler((_, args) =>
        {
            savedEvents += args.Documents.Count;
            return Task.CompletedTask;
        });

        // Act
        var result = await _job.RunAsync(TestCancellationToken);

        // Assert
        Assert.Equal(JobResult.Success, result);
        Assert.Equal(0, savedEvents);
    }

    [Theory]
    [InlineData("inactive-session", null)]
    [InlineData(null, "blake@exceptionless.io")]
    [InlineData(null, null)]
    public async Task RunAsync_InactiveSessionWithoutHeartbeat_ClosesSessionAtLastActivity(string? sessionId, string? userIdentity)
    {
        // Arrange
        var sessionStart = _eventData.GenerateEvent(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId2, occurrenceDate: DateTimeOffset.UtcNow.SubtractMinutes(10), type: Event.KnownTypes.Session, sessionId: sessionId, userIdentity: userIdentity, generateTags: false, generateData: false);
        sessionStart.UpdateSessionStart(sessionStart.Date.UtcDateTime.AddMinutes(1));
        await _eventRepository.AddAsync(sessionStart, o => o.ImmediateConsistency());

        // Act
        var result = await _job.RunAsync(TestCancellationToken);

        // Assert
        Assert.Equal(JobResult.Success, result);
        var closedSession = await _eventRepository.GetByIdAsync(sessionStart.Id);
        Assert.NotNull(closedSession);
        Assert.Equal(60, closedSession.Value);
        Assert.Equal(sessionStart.Date.UtcDateTime.AddMinutes(1), closedSession.GetSessionEndTime());
    }

    [Theory]
    [InlineData(null, HealthStatus.Healthy)]
    [InlineData(4, HealthStatus.Healthy)]
    [InlineData(6, HealthStatus.Unhealthy)]
    public async Task CheckHealthAsync_ByTimeSinceLastRun_ReturnsStatus(int? minutesSinceLastRun, HealthStatus expectedStatus)
    {
        // Arrange: the registered job is shared, so it may have run in another test.
        var serializer = GetService<ITextSerializer>();
        var resiliencePolicyProvider = GetService<IResiliencePolicyProvider>();
        var job = new CloseInactiveSessionsJob(_eventRepository, _cache, serializer, TimeProvider, resiliencePolicyProvider, Log);
        if (minutesSinceLastRun.HasValue)
        {
            await job.RunAsync(TestCancellationToken);
            TimeProvider.Advance(TimeSpan.FromMinutes(minutesSinceLastRun.Value));
        }

        // Act
        var result = await job.CheckHealthAsync(new HealthCheckContext(), TestCancellationToken);

        // Assert
        Assert.Equal(expectedStatus, result.Status);
    }

    [Fact]
    public async Task WillNotCloseIdentitySessionsInDifferentEnvironmentsAsDuplicates()
    {
        // Arrange
        const string userId = "blake@exceptionless.io";
        var event1 = GenerateEvent(DateTimeOffset.Now.SubtractMinutes(5), userId);
        event1.Environment = "Production";
        var event2 = GenerateEvent(DateTimeOffset.Now.SubtractMinutes(5), userId);
        event2.Environment = "staging";
        var event3 = GenerateEvent(DateTimeOffset.Now.SubtractMinutes(5), userId);
        event3.Environment = "production";

        var contexts = await _pipeline.RunAsync(new[] { event1, event2, event3 }, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.True(contexts.All(c => !c.HasError));
        Assert.True(contexts.All(c => !c.IsCancelled));
        Assert.True(contexts.All(c => c.IsProcessed));

        await RefreshDataAsync();
        var events = await _eventRepository.GetAllAsync();
        var initialSessionStarts = events.Documents.Where(e => e.IsSessionStart()).ToList();
        Assert.Equal(2, initialSessionStarts.Count);
        Assert.DoesNotContain(initialSessionStarts, e => e.HasSessionEndTime());

        await _cache.SetAsync($"Project:{initialSessionStarts.First().ProjectId}:heartbeat:{userId.ToSHA1()}", DateTime.UtcNow.SubtractMinutes(1));
        _job.DefaultInactivePeriod = TimeSpan.FromMinutes(3);

        // Act
        var result = await _job.RunAsync(TestCancellationToken);
        await RefreshDataAsync();
        var sessionStarts = (await _eventRepository.GetAllAsync()).Documents.Where(e => e.IsSessionStart()).ToList();

        // Assert
        Assert.Equal(JobResult.Success, result);
        Assert.Equal(2, sessionStarts.Count);
        Assert.DoesNotContain(sessionStarts, e => e.HasSessionEndTime());
    }

    [Fact]
    public async Task WillApplyIdentityHeartbeatToEnvironmentSessionsOnDifferentPages()
    {
        // Arrange
        const string userId = "blake@exceptionless.io";
        var production = GenerateEvent(DateTimeOffset.Now.SubtractMinutes(5), userId);
        production.Environment = "production";
        var staging = GenerateEvent(DateTimeOffset.Now.SubtractMinutes(10), userId);
        staging.Environment = "staging";

        // Open sessions are paged newest first, 100 at a time, so these place the staging session on the second page.
        var events = new List<PersistentEvent> { production, staging };
        for (int i = 0; i < 100; i++)
            events.Add(GenerateEvent(DateTimeOffset.Now.SubtractMinutes(6).SubtractSeconds(i), $"user-{i}@exceptionless.io"));

        var contexts = await _pipeline.RunAsync(events, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.True(contexts.All(c => !c.HasError));

        await RefreshDataAsync();
        var initialSessionStarts = (await _eventRepository.GetAllAsync(o => o.PageLimit(500))).Documents.Where(e => e.IsSessionStart()).ToList();
        Assert.Equal(102, initialSessionStarts.Count);

        string heartbeatKey = $"Project:{initialSessionStarts.First().ProjectId}:heartbeat:{userId.ToSHA1()}";
        await _cache.SetAsync(heartbeatKey, DateTime.UtcNow.SubtractMinutes(1));
        _job.DefaultInactivePeriod = TimeSpan.FromMinutes(3);

        // A newer heartbeat arrives after the first page applied the original one, so the second page reads it.
        var latestHeartbeatUtc = DateTime.UtcNow;
        bool isFirstPage = true;
        using var handler = _eventRepository.DocumentsSaved.AddHandler(async (_, _) =>
        {
            if (isFirstPage)
            {
                isFirstPage = false;
                await _cache.SetAsync(heartbeatKey, latestHeartbeatUtc);
            }
        });

        // Act
        var result = await _job.RunAsync(TestCancellationToken);
        await RefreshDataAsync();
        var sessionStarts = (await _eventRepository.GetAllAsync(o => o.PageLimit(500))).Documents.Where(e => e.IsSessionStart()).ToList();
        var heartbeat = await _cache.GetAsync<DateTime>(heartbeatKey);

        // Assert
        Assert.Equal(JobResult.Success, result);
        Assert.False(isFirstPage);
        var openSessions = sessionStarts.Where(e => !e.HasSessionEndTime()).ToList();
        Assert.Equal(2, openSessions.Count);
        Assert.Equal(["production", "staging"], openSessions.Select(e => e.Environment).Order());
        // The production session has not applied the newer heartbeat yet, so it is left for the next run.
        Assert.True(heartbeat.HasValue);
        Assert.Equal(latestHeartbeatUtc, heartbeat.Value);
    }

    [Fact]
    public async Task WillKeepHeartbeatsWhenRunIsCancelledBeforeEveryPageIsProcessed()
    {
        // Arrange
        string heartbeatKey = await CreateSessionWithHeartbeatAsync();

        // Cancels after the job saves its first page, before it checks for another page.
        using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(TestCancellationToken);
        int savedSessions = 0;
        using var handler = _eventRepository.DocumentsSaved.AddHandler((_, args) =>
        {
            savedSessions += args.Documents.Count;
            cancellationTokenSource.Cancel();
            return Task.CompletedTask;
        });

        _job.DefaultInactivePeriod = TimeSpan.FromMinutes(3);

        // Act
        await _job.RunAsync(cancellationTokenSource.Token);
        bool heartbeatExists = await _cache.ExistsAsync(heartbeatKey);

        // Assert
        Assert.Equal(1, savedSessions);
        Assert.True(heartbeatExists);
    }

    [Fact]
    public async Task WillKeepHeartbeatsWrittenWhileSessionPagesAreProcessed()
    {
        // Arrange
        string heartbeatKey = await CreateSessionWithHeartbeatAsync();

        // A heartbeat arrives after the job has applied the one it read.
        var latestHeartbeatUtc = DateTime.UtcNow;
        using var handler = _eventRepository.DocumentsSaved.AddHandler(async (_, _) => await _cache.SetAsync(heartbeatKey, latestHeartbeatUtc));

        _job.DefaultInactivePeriod = TimeSpan.FromMinutes(3);

        // Act
        var result = await _job.RunAsync(TestCancellationToken);
        var heartbeat = await _cache.GetAsync<DateTime>(heartbeatKey);

        // Assert
        Assert.Equal(JobResult.Success, result);
        Assert.True(heartbeat.HasValue);
        Assert.Equal(latestHeartbeatUtc, heartbeat.Value);
    }

    private async Task<string> CreateSessionWithHeartbeatAsync()
    {
        const string userId = "blake@exceptionless.io";
        var contexts = await _pipeline.RunAsync(new[] { GenerateEvent(DateTimeOffset.Now.SubtractMinutes(5), userId) }, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.True(contexts.All(c => !c.HasError));
        await RefreshDataAsync();

        string heartbeatKey = $"Project:{TestConstants.ProjectId}:heartbeat:{userId.ToSHA1()}";
        await _cache.SetAsync(heartbeatKey, DateTime.UtcNow.SubtractMinutes(1));
        return heartbeatKey;
    }

    [Fact]
    public async Task WillNotCloseDuplicateIdentitySessionsWithSessionIdHeartbeat()
    {
        const string userId = "blake@exceptionless.io";
        const string sessionId = "123456789";
        var event1 = GenerateEvent(DateTimeOffset.Now.SubtractMinutes(5), userId);
        var event2 = GenerateEvent(DateTimeOffset.Now.SubtractMinutes(5), userId, sessionId: sessionId);

        var contexts = await _pipeline.RunAsync(new[] { event1, event2 }, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.True(contexts.All(c => !c.HasError));
        Assert.True(contexts.All(c => !c.IsCancelled));
        Assert.True(contexts.All(c => c.IsProcessed));

        await RefreshDataAsync();
        var events = await _eventRepository.GetAllAsync();
        Assert.Equal(4, events.Total);
        Assert.Equal(2, events.Documents.Where(e => !String.IsNullOrEmpty(e.GetSessionId())).Select(e => e.GetSessionId()).Distinct().Count());
        var sessionStarts = events.Documents.Where(e => e.IsSessionStart()).ToList();
        Assert.Equal(0, sessionStarts.Sum(e => e.Value));
        Assert.DoesNotContain(sessionStarts, e => e.HasSessionEndTime());

        var utcNow = DateTime.UtcNow;
        await _cache.SetAsync($"Project:{sessionStarts.First().ProjectId}:heartbeat:{userId.ToSHA1()}", utcNow.SubtractMinutes(1));
        await _cache.SetAsync($"Project:{sessionStarts.First().ProjectId}:heartbeat:{sessionId.ToSHA1()}", utcNow.SubtractMinutes(1));

        _job.DefaultInactivePeriod = TimeSpan.FromMinutes(3);
        Assert.Equal(JobResult.Success, await _job.RunAsync(TestCancellationToken));
        await RefreshDataAsync();
        events = await _eventRepository.GetAllAsync();
        Assert.Equal(4, events.Total);

        sessionStarts = events.Documents.Where(e => e.IsSessionStart()).ToList();
        Assert.Equal(2, sessionStarts.Count);
        Assert.Equal(2, sessionStarts.Count(e => !e.HasSessionEndTime()));
        Assert.Equal(0, sessionStarts.Count(e => e.HasSessionEndTime()));
    }

    [Theory]
    [InlineData(1, true, null, false)]
    [InlineData(1, true, 70, false)]
    [InlineData(1, false, 50, false)]
    [InlineData(1, true, 50, true)]
    [InlineData(60, false, null, false)]
    public async Task CloseInactiveSessions(int defaultInactivePeriodInMinutes, bool willCloseSession, int? sessionHeartbeatUpdatedAgoInSeconds, bool heartbeatClosesSession)
    {
        const string userId = "blake@exceptionless.io";
        var ev = GenerateEvent(DateTimeOffset.Now.SubtractMinutes(5), userId);

        var context = await _pipeline.RunAsync(ev, _organizationData.GenerateSampleOrganization(_billingManager, _plans), _projectData.GenerateSampleProject());
        Assert.False(context.HasError, context.ErrorMessage);
        Assert.False(context.IsCancelled);
        Assert.True(context.IsProcessed);

        await RefreshDataAsync();
        var events = await _eventRepository.GetAllAsync();
        Assert.Equal(2, events.Total);
        Assert.Single(events.Documents.Where(e => !String.IsNullOrEmpty(e.GetSessionId())).Select(e => e.GetSessionId()).Distinct());
        var sessionStart = events.Documents.First(e => e.IsSessionStart());
        Assert.Equal(0, sessionStart.Value);
        Assert.False(sessionStart.HasSessionEndTime());

        var utcNow = DateTime.UtcNow;
        if (sessionHeartbeatUpdatedAgoInSeconds.HasValue)
        {
            await _cache.SetAsync($"Project:{sessionStart.ProjectId}:heartbeat:{userId.ToSHA1()}", utcNow.SubtractSeconds(sessionHeartbeatUpdatedAgoInSeconds.Value));
            if (heartbeatClosesSession)
                await _cache.SetAsync($"Project:{sessionStart.ProjectId}:heartbeat:{userId.ToSHA1()}-close", true);
        }

        _job.DefaultInactivePeriod = TimeSpan.FromMinutes(defaultInactivePeriodInMinutes);
        Assert.Equal(JobResult.Success, await _job.RunAsync(TestCancellationToken));
        await RefreshDataAsync();
        events = await _eventRepository.GetAllAsync();
        Assert.Equal(2, events.Total);

        sessionStart = events.Documents.First(e => e.IsSessionStart());
        // Event values are persisted as doubles, so compare at that precision.
        double sessionStartDuration = sessionHeartbeatUpdatedAgoInSeconds.HasValue ? (utcNow.SubtractSeconds(sessionHeartbeatUpdatedAgoInSeconds.Value) - sessionStart.Date.UtcDateTime).TotalSeconds : 0;
        double? sessionStartValue = (double?)sessionStart.Value;
        if (willCloseSession)
        {
            Assert.Equal(sessionStartDuration, sessionStartValue);
            Assert.True(sessionStart.HasSessionEndTime());
        }
        else
        {
            Assert.Equal(sessionStartDuration, sessionStartValue);
            Assert.False(sessionStart.HasSessionEndTime());
        }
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

            await _organizationRepository.AddAsync(organization, o => o.Cache());
        }

        await _projectRepository.AddAsync(_projectData.GenerateSampleProjects(), o => o.Cache());

        foreach (var user in _userData.GenerateSampleUsers())
        {
            if (user.Id == TestConstants.UserId)
            {
                user.OrganizationIds.Add(TestConstants.OrganizationId2);
                user.OrganizationIds.Add(TestConstants.OrganizationId3);
            }

            if (!user.IsEmailAddressVerified)
                user.ResetVerifyEmailAddressTokenAndExpiration(TimeProvider);

            await _userRepository.AddAsync(user, o => o.Cache());
        }

        await RefreshDataAsync();
    }

    private PersistentEvent GenerateEvent(DateTimeOffset? occurrenceDate = null, string? userIdentity = null, string? type = null, string? sessionId = null)
    {
        occurrenceDate ??= DateTimeOffset.Now;
        return _eventData.GenerateEvent(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, generateTags: false, generateData: false, occurrenceDate: occurrenceDate, userIdentity: userIdentity, type: type, sessionId: sessionId);
    }
}
