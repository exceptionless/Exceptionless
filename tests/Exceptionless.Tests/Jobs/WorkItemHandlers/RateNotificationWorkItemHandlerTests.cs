using Exceptionless.Core.Billing;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Jobs.WorkItemHandlers;
using Exceptionless.Core.Mail;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Repositories;
using Exceptionless.Tests.Mail;
using Exceptionless.Tests.Utility;
using Foundatio.Jobs;
using Foundatio.Queues;
using Foundatio.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using DataDictionary = Exceptionless.Core.Models.DataDictionary;

namespace Exceptionless.Tests.Jobs.WorkItemHandlers;

/// <summary>
/// Covers rate notifications from the event pipeline to the email.
/// </summary>
public sealed class RateNotificationWorkItemHandlerTests : IntegrationTestsBase
{
    private const int Threshold = 3;
    private const string OrganizationId = "664ec4c1f12e4f2b7a0d6001";
    private const string ProjectId = "664ec4c1f12e4f2b7a0d6002";
    private const string UserId = "664ec4c1f12e4f2b7a0d6003";
    private static readonly RateNotification _rule = new() { Events = RateNotificationEvents.Errors, Threshold = Threshold, WindowMinutes = 5, CooldownMinutes = 60 };

    private readonly BillingManager _billingManager;
    private readonly BillingPlans _billingPlans;
    private readonly EventData _eventData;
    private readonly EventPipeline _pipeline;
    private readonly CountingMailer _mailer;
    private readonly IOrganizationRepository _organizationRepository;
    private readonly IProjectRepository _projectRepository;
    private readonly IStackRepository _stackRepository;
    private readonly IUserRepository _userRepository;
    private readonly IQueue<WorkItemData> _workItemQueue;
    private readonly WorkItemJob _workItemJob;

    public RateNotificationWorkItemHandlerTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _billingManager = GetService<BillingManager>();
        _billingPlans = GetService<BillingPlans>();
        _eventData = GetService<EventData>();
        _pipeline = GetService<EventPipeline>();
        _mailer = GetService<CountingMailer>();
        _organizationRepository = GetService<IOrganizationRepository>();
        _projectRepository = GetService<IProjectRepository>();
        _stackRepository = GetService<IStackRepository>();
        _userRepository = GetService<IUserRepository>();
        _workItemQueue = GetService<IQueue<WorkItemData>>();
        _workItemJob = GetService<WorkItemJob>();
    }

    protected override void RegisterServices(IServiceCollection services)
    {
        base.RegisterServices(services);
        services.AddSingleton<CountingMailer>();
        services.ReplaceSingleton<IMailer>(serviceProvider => serviceProvider.GetRequiredService<CountingMailer>());
    }

    protected override async Task ResetDataAsync()
    {
        await base.ResetDataAsync();
        _mailer.Reset();
        await _workItemQueue.DeleteQueueAsync();
        TimeProvider.SetUtcNow(new DateTime(2026, 5, 15, 12, 0, 0, DateTimeKind.Utc));

        var organizationData = GetService<OrganizationData>();
        var projectData = GetService<ProjectData>();
        var userData = GetService<UserData>();
        await _organizationRepository.AddAsync(organizationData.GenerateOrganization(_billingManager, _billingPlans, id: OrganizationId, plan: _billingPlans.SmallPlan), o => o.ImmediateConsistency().Cache());

        var project = projectData.GenerateProject(id: ProjectId, organizationId: OrganizationId, name: "Rate Project");
        project.IsConfigured = true;
        project.NotificationSettings[UserId] = new NotificationSettings { RateNotifications = [_rule] };
        await _projectRepository.AddAsync(project, o => o.ImmediateConsistency().Cache());

        var user = userData.GenerateUser(id: UserId, organizationId: OrganizationId, emailAddress: "rate@exceptionless.test");
        user.MarkEmailAddressVerified();
        user.EmailNotificationsEnabled = true;
        await _userRepository.AddAsync(user, o => o.ImmediateConsistency().Cache());
    }

    [Fact]
    public async Task RunAsync_ErrorsReachThreshold_EmailsOnceUntilTheCooldownEnds()
    {
        // Arrange
        await IngestAsync(Threshold - 1);
        await RunQueuedWorkItemsAsync();
        int emailsBelowThreshold = _mailer.RateNotificationCalls.Count;

        // Act
        await IngestAsync(2);
        await RunQueuedWorkItemsAsync();
        await IngestAsync(Threshold);
        await RunQueuedWorkItemsAsync();
        int emailsDuringCooldown = _mailer.RateNotificationCalls.Count;
        TimeProvider.Advance(TimeSpan.FromMinutes(_rule.CooldownMinutes));
        await IngestAsync(Threshold);
        await RunQueuedWorkItemsAsync();

        // Assert
        Assert.Equal(0, emailsBelowThreshold);
        Assert.Equal(1, emailsDuringCooldown);
        Assert.Equal(2, _mailer.RateNotificationCalls.Count);
        Assert.Equal(new RateNotificationCall(UserId, ProjectId, _rule, 4, new DateTime(2026, 5, 15, 12, 0, 0, DateTimeKind.Utc)), _mailer.RateNotificationCalls[0]);
    }

    [Theory]
    [InlineData("bot")]
    [InlineData("ignored stack")]
    [InlineData("muted environment")]
    [InlineData("free plan")]
    public async Task RunAsync_EventsThatDoNotNotify_AreNotCounted(string scenario)
    {
        // Arrange
        Action<PersistentEvent>? configureEvent = null;
        switch (scenario)
        {
            case "bot":
                configureEvent = ev => ev.AddRequestInfo(new RequestInfo { UserAgent = "Mozilla/5.0 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)" });
                break;
            case "ignored stack":
                var ignored = Assert.Single(await IngestAsync(1));
                var stack = await _stackRepository.GetByIdAsync(ignored.StackId);
                stack!.Status = StackStatus.Ignored;
                await _stackRepository.SaveAsync(stack, o => o.ImmediateConsistency().Cache());
                break;
            case "muted environment":
                await UpdateProjectAsync(p => p.Environments = [new ProjectEnvironment { Name = "dev", Notify = false }]);
                configureEvent = ev => ev.Environment = "dev";
                break;
            case "free plan":
                await UpdateOrganizationAsync(o => _billingManager.ApplyBillingPlan(o, _billingPlans.FreePlan));
                break;
        }

        // Act
        await IngestAsync(Threshold, configureEvent);
        var queue = await _workItemQueue.GetQueueStatsAsync();

        // Assert
        Assert.Equal(0, queue.Queued);
    }

    [Theory]
    [InlineData("rule removed")]
    [InlineData("rule changed")]
    [InlineData("project deleted")]
    [InlineData("organization deleted")]
    [InlineData("plan without notifications")]
    [InlineData("removed from the organization")]
    [InlineData("email notifications turned off")]
    [InlineData("email address not verified")]
    [InlineData("user deleted")]
    public async Task RunAsync_NoLongerAllowedWhenProcessed_SendsNothing(string scenario)
    {
        // Arrange
        await IngestAsync(Threshold);
        switch (scenario)
        {
            case "rule removed":
                await UpdateProjectAsync(p => p.NotificationSettings[UserId].RateNotifications = []);
                break;
            case "rule changed":
                await UpdateProjectAsync(p => p.NotificationSettings[UserId].RateNotifications = [_rule with { Threshold = 1000 }]);
                break;
            case "project deleted":
                await UpdateProjectAsync(p => p.IsDeleted = true);
                break;
            case "organization deleted":
                await UpdateOrganizationAsync(o => o.IsDeleted = true);
                break;
            case "plan without notifications":
                await UpdateOrganizationAsync(o => _billingManager.ApplyBillingPlan(o, _billingPlans.FreePlan));
                break;
            case "removed from the organization":
                await UpdateUserAsync(u => u.OrganizationIds.Clear());
                break;
            case "email notifications turned off":
                await UpdateUserAsync(u => u.EmailNotificationsEnabled = false);
                break;
            case "email address not verified":
                await UpdateUserAsync(u => u.ResetVerifyEmailAddressTokenAndExpiration(TimeProvider));
                break;
            case "user deleted":
                await _userRepository.RemoveAsync(UserId, o => o.ImmediateConsistency());
                break;
        }

        // Act
        var result = await _workItemJob.RunAsync(TestCancellationToken);
        var queue = await _workItemQueue.GetQueueStatsAsync();

        // Assert
        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(1, queue.Completed);
        Assert.Empty(_mailer.RateNotificationCalls);
    }

    [Fact]
    public async Task RunAsync_UserCannotReceiveEmail_QueuesAgainOnlyAfterTheCooldown()
    {
        // Arrange
        await UpdateUserAsync(u => u.EmailNotificationsEnabled = false);
        await IngestAsync(Threshold);
        await RunQueuedWorkItemsAsync();

        // Act
        TimeProvider.Advance(TimeSpan.FromMinutes(6));
        await IngestAsync(Threshold);
        var duringCooldown = await _workItemQueue.GetQueueStatsAsync();
        await UpdateUserAsync(u => u.EmailNotificationsEnabled = true);
        TimeProvider.Advance(TimeSpan.FromMinutes(_rule.CooldownMinutes));
        await IngestAsync(Threshold);
        await RunQueuedWorkItemsAsync();

        // Assert
        Assert.Equal(1, duringCooldown.Enqueued);
        Assert.Single(_mailer.RateNotificationCalls);
    }

    [Fact]
    public async Task RunAsync_RuleCheckFails_StillProcessesTheEvents()
    {
        // Arrange
        var organization = await _organizationRepository.GetByIdAsync(OrganizationId);
        var project = await _projectRepository.GetByIdAsync(ProjectId);
        project!.NotificationSettings.Clear();
        project.NotificationSettings["invalid"] = null!;

        // Act
        var contexts = await _pipeline.RunAsync(CreateEvents(Threshold), organization!, project);
        var queue = await _workItemQueue.GetQueueStatsAsync();

        // Assert
        Assert.Equal(Threshold, contexts.Count);
        Assert.All(contexts, context => Assert.True(context.IsProcessed, context.ErrorMessage));
        Assert.Equal(0, queue.Enqueued);
    }

    [Fact]
    public async Task RunAsync_CooldownChangedWhileQueued_StillSends()
    {
        // Arrange
        await IngestAsync(Threshold);
        await UpdateProjectAsync(p => p.NotificationSettings[UserId].RateNotifications = [_rule with { CooldownMinutes = 1440 }]);

        // Act
        await RunQueuedWorkItemsAsync();

        // Assert
        Assert.Equal(1440, Assert.Single(_mailer.RateNotificationCalls).Rule.CooldownMinutes);
    }

    [Fact]
    public async Task RunAsync_SecondWorkerDuringDelivery_SendsOneEmail()
    {
        // Arrange
        JobResult? secondWorkerResult = null;
        _mailer.OnRateNotification = async () =>
        {
            _mailer.OnRateNotification = null;
            TimeProvider.Advance(TimeSpan.FromMinutes(4));
            await IngestAsync(Threshold);
            await EnqueueAgainAsync();
            secondWorkerResult = await _workItemJob.RunAsync(TestCancellationToken);
        };
        await IngestAsync(Threshold);

        // Act
        var firstWorkerResult = await _workItemJob.RunAsync(TestCancellationToken);
        await EnqueueAgainAsync();
        var repeatedResult = await _workItemJob.RunAsync(TestCancellationToken);

        // Assert
        Assert.True(firstWorkerResult.IsSuccess);
        Assert.NotNull(secondWorkerResult);
        Assert.True(secondWorkerResult.IsCancelled);
        Assert.True(repeatedResult.IsSuccess);
        Assert.Single(_mailer.RateNotificationCalls);
    }

    [Fact]
    public async Task RunAsync_CrashBeforeEmailIsRecorded_SendsAgainInsteadOfSilencingTheRule()
    {
        // Arrange
        _mailer.OnRateNotification = () =>
        {
            _mailer.OnRateNotification = null;
            throw new InvalidOperationException("Simulated crash.");
        };
        await IngestAsync(Threshold);
        var failedResult = await _workItemJob.RunAsync(TestCancellationToken);
        await _workItemQueue.DeleteQueueAsync();
        TimeProvider.Advance(TimeSpan.FromMinutes(5).Add(TimeSpan.FromSeconds(1)));

        // Act
        await IngestAsync(1);
        var result = await _workItemJob.RunAsync(TestCancellationToken);
        await IngestAsync(Threshold);
        await RunQueuedWorkItemsAsync();

        // Assert
        Assert.False(failedResult.IsSuccess);
        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(2, _mailer.RateNotificationCalls.Count);
    }

    [Fact]
    public async Task RunAsync_PreviousWorkerDiedHoldingLock_SendsWhenTheQueueRedelivers()
    {
        // Arrange
        var handler = GetService<RateNotificationWorkItemHandler>();
        await IngestAsync(Threshold);
        var abandonedLock = await handler.GetWorkItemLockAsync(CreateWorkItem(), TestCancellationToken);
        Assert.NotNull(abandonedLock);
        TimeProvider.Advance(TimeSpan.FromHours(1));

        // Act
        await RunQueuedWorkItemsAsync();

        // Assert
        Assert.Single(_mailer.RateNotificationCalls);
    }

    private RateNotificationWorkItem CreateWorkItem() => new()
    {
        ProjectId = ProjectId,
        UserId = UserId,
        RuleKey = _rule.GetKey(),
        EventCount = Threshold,
        ReachedUtc = TimeProvider.GetUtcNow().UtcDateTime
    };

    /// <summary>
    /// RunUntilEmptyAsync would wait 30 seconds for a work item when nothing is queued.
    /// </summary>
    private async Task RunQueuedWorkItemsAsync()
    {
        while ((await _workItemQueue.GetQueueStatsAsync()).Queued > 0)
            await _workItemJob.RunAsync(TestCancellationToken);
    }

    private Task EnqueueAgainAsync() => _workItemQueue.EnqueueAsync(CreateWorkItem());

    private async Task<IReadOnlyCollection<PersistentEvent>> IngestAsync(int count, Action<PersistentEvent>? configure = null)
    {
        var organization = await _organizationRepository.GetByIdAsync(OrganizationId, o => o.Cache());
        var project = await _projectRepository.GetByIdAsync(ProjectId, o => o.Cache());
        var events = CreateEvents(count, configure);

        var contexts = await _pipeline.RunAsync(events, organization!, project!);
        Assert.All(contexts, context => Assert.True(context.IsProcessed, context.ErrorMessage));
        return events;
    }

    private List<PersistentEvent> CreateEvents(int count, Action<PersistentEvent>? configure = null)
    {
        return Enumerable.Range(0, count).Select(_ =>
        {
            var ev = _eventData.GenerateEvent(organizationId: OrganizationId, projectId: ProjectId, type: Event.KnownTypes.Error, generateData: false, generateTags: false, occurrenceDate: TimeProvider.GetUtcNow());
            ev.Data = new DataDictionary { { Event.KnownDataKeys.SimpleError, new SimpleError { Message = "Boom", Type = "Test.BoomException", StackTrace = "at Boom()" } } };
            configure?.Invoke(ev);
            return ev;
        }).ToList();
    }

    private async Task UpdateOrganizationAsync(Action<Organization> update)
    {
        var organization = await _organizationRepository.GetByIdAsync(OrganizationId);
        update(organization!);
        await _organizationRepository.SaveAsync(organization!, o => o.ImmediateConsistency().Cache());
    }

    private async Task UpdateProjectAsync(Action<Project> update)
    {
        var project = await _projectRepository.GetByIdAsync(ProjectId);
        update(project!);
        await _projectRepository.SaveAsync(project!, o => o.ImmediateConsistency().Cache());
    }

    private async Task UpdateUserAsync(Action<User> update)
    {
        var user = await _userRepository.GetByIdAsync(UserId);
        update(user!);
        await _userRepository.SaveAsync(user!, o => o.ImmediateConsistency().Cache());
    }
}
