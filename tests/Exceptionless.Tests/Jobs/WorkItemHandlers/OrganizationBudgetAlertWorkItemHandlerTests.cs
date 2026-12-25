using Exceptionless.Core.Billing;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Jobs.WorkItemHandlers;
using Exceptionless.Core.Mail;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Exceptionless.Tests.Mail;
using Exceptionless.Tests.Utility;
using Foundatio.Jobs;
using Foundatio.Queues;
using Foundatio.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Exceptionless.Tests.Jobs.WorkItemHandlers;

public class OrganizationBudgetAlertWorkItemHandlerTests : IntegrationTestsBase
{
    private const string OrganizationId = "664ec4c1f12e4f2b7a0d3101";
    private const string OtherOrganizationId = "664ec4c1f12e4f2b7a0d3102";

    // One more than a page of users, so the alert has to reach the second page.
    private const int EligibleUserCount = 11;

    // The queue redelivers the work item of a dead worker after this long.
    private static readonly TimeSpan _workItemQueueTimeout = TimeSpan.FromHours(1);

    private readonly CountingMailer _mailer;
    private readonly BudgetAlertService _budgetAlertService;
    private readonly IOrganizationRepository _organizationRepository;
    private readonly IUserRepository _userRepository;
    private readonly IQueue<WorkItemData> _workItemQueue;
    private readonly WorkItemJob _workItemJob;

    public OrganizationBudgetAlertWorkItemHandlerTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _mailer = GetService<CountingMailer>();
        _budgetAlertService = GetService<BudgetAlertService>();
        _organizationRepository = GetService<IOrganizationRepository>();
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
        TimeProvider.SetUtcNow(new DateTime(2026, 5, 15, 12, 0, 0, DateTimeKind.Utc));

        var billingPlans = GetService<BillingPlans>();
        var organization = GetService<OrganizationData>().GenerateOrganization(GetService<BillingManager>(), billingPlans, id: OrganizationId, name: "Budget Organization", plan: billingPlans.SmallPlan);
        organization.MaxEventsPerMonth = 1000;
        organization.BudgetAlertSettings = new OrganizationBudgetAlertSettings { Enabled = true, Thresholds = [50] };
        organization.GetCurrentUsage(TimeProvider).Total = 600;
        await _organizationRepository.AddAsync(organization, o => o.ImmediateConsistency().Cache());

        var users = Enumerable.Range(1, EligibleUserCount).Select(i => CreateUser(i, OrganizationId, isVerified: true, notificationsEnabled: true)).ToList();
        users.Add(CreateUser(21, OrganizationId, isVerified: false, notificationsEnabled: true));
        users.Add(CreateUser(22, OrganizationId, isVerified: true, notificationsEnabled: false));
        users.Add(CreateUser(23, OtherOrganizationId, isVerified: true, notificationsEnabled: true));
        await _userRepository.AddAsync(users, o => o.ImmediateConsistency());
    }

    [Fact]
    public async Task RunAsync_DueAlert_EmailsVerifiedMembersWithNotificationsOnce()
    {
        // Arrange
        var organization = await GetOrganizationAsync();
        await _budgetAlertService.EnqueueDueAlertAsync(organization);

        // Act
        var result = await _workItemJob.RunAsync(TestCancellationToken);
        await _workItemQueue.EnqueueAsync(new OrganizationBudgetAlertWorkItem { OrganizationId = OrganizationId });
        var repeatedResult = await _workItemJob.RunAsync(TestCancellationToken);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.True(repeatedResult.IsSuccess);
        AssertEveryEligibleUserWasEmailedOnce();
        Assert.All(_mailer.OrganizationBudgetAlertCalls, call =>
        {
            Assert.Equal(OrganizationId, call.OrganizationId);
            Assert.Equal(50, call.Alert.Threshold);
            Assert.Equal(600, call.Alert.CurrentEventCount);
            Assert.Equal(1000, call.Alert.EventLimit);
        });
        Assert.Null(await _budgetAlertService.GetDueAlertAsync(organization));
    }

    [Fact]
    public async Task RunAsync_HigherThresholdReachedWhileQueued_EmailsOnlyTheHighest()
    {
        // Arrange
        var organization = await GetOrganizationAsync();
        organization.BudgetAlertSettings!.Thresholds.Add(80);
        await _budgetAlertService.EnqueueDueAlertAsync(organization);
        organization.GetCurrentUsage(TimeProvider).Total = 850;
        await _organizationRepository.SaveAsync(organization, o => o.ImmediateConsistency().Cache());
        await _budgetAlertService.EnqueueDueAlertAsync(organization);

        // Act
        var firstResult = await _workItemJob.RunAsync(TestCancellationToken);
        var secondResult = await _workItemJob.RunAsync(TestCancellationToken);

        // Assert
        Assert.True(firstResult.IsSuccess);
        Assert.True(secondResult.IsSuccess);
        AssertEveryEligibleUserWasEmailedOnce();
        Assert.All(_mailer.OrganizationBudgetAlertCalls, call => Assert.Equal(80, call.Alert.Threshold));
    }

    [Fact]
    public async Task RunAsync_DeliveryFailsPartway_RetryEmailsOnlyRemainingMembers()
    {
        // Arrange
        var organization = await GetOrganizationAsync();
        int attempts = 0;
        _mailer.OnOrganizationBudgetAlert = () => ++attempts == 3 ? throw new InvalidOperationException("Simulated mailer failure.") : Task.CompletedTask;
        await _budgetAlertService.EnqueueDueAlertAsync(organization);

        // Act
        var failedResult = await _workItemJob.RunAsync(TestCancellationToken);
        int emailsBeforeRetry = _mailer.OrganizationBudgetAlertCalls.Count;
        await _budgetAlertService.EnqueueDueAlertAsync(organization);
        var retryResult = await _workItemJob.RunAsync(TestCancellationToken);

        // Assert
        Assert.False(failedResult.IsSuccess);
        Assert.Equal(2, emailsBeforeRetry);
        Assert.True(retryResult.IsSuccess);
        AssertEveryEligibleUserWasEmailedOnce();
    }

    [Fact]
    public async Task RunAsync_CrashAfterEmailBeforeItIsRecorded_RepeatsOneEmailInsteadOfMissingAny()
    {
        // Arrange
        var organization = await GetOrganizationAsync();
        var alert = await _budgetAlertService.GetDueAlertAsync(organization);
        Assert.NotNull(alert);
        foreach (int number in Enumerable.Range(1, EligibleUserCount))
            _mailer.OrganizationBudgetAlertCalls.Add(new OrganizationBudgetAlertCall(GetUserId(number), OrganizationId, alert));
        foreach (int number in Enumerable.Range(1, EligibleUserCount - 1))
            await _budgetAlertService.MarkSentToUserAsync(OrganizationId, alert, GetUserId(number));

        // Act
        await _budgetAlertService.EnqueueDueAlertAsync(organization);
        var result = await _workItemJob.RunAsync(TestCancellationToken);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(EligibleUserCount + 1, _mailer.OrganizationBudgetAlertCalls.Count);
        Assert.Equal(GetUserId(EligibleUserCount), _mailer.OrganizationBudgetAlertCalls[^1].UserId);
        Assert.Null(await _budgetAlertService.GetDueAlertAsync(organization));
    }

    [Fact]
    public async Task RunAsync_SecondWorkerDuringDelivery_SendsOneEmailPerMember()
    {
        // Arrange
        var organization = await GetOrganizationAsync();
        JobResult? secondWorkerResult = null;
        _mailer.OnOrganizationBudgetAlert = async () =>
        {
            _mailer.OnOrganizationBudgetAlert = null;
            await _budgetAlertService.EnqueueDueAlertAsync(organization);
            secondWorkerResult = await _workItemJob.RunAsync(TestCancellationToken);
        };
        await _budgetAlertService.EnqueueDueAlertAsync(organization);

        // Act
        var firstWorkerResult = await _workItemJob.RunAsync(TestCancellationToken);

        // Assert
        Assert.True(firstWorkerResult.IsSuccess);
        Assert.NotNull(secondWorkerResult);
        Assert.True(secondWorkerResult.IsCancelled);
        AssertEveryEligibleUserWasEmailedOnce();
    }

    [Fact]
    public async Task RunAsync_PreviousWorkerDiedHoldingLock_SendsBeforeQueueRetriesRunOut()
    {
        // Arrange
        var organization = await GetOrganizationAsync();
        var handler = GetService<OrganizationBudgetAlertWorkItemHandler>();
        var workItem = new OrganizationBudgetAlertWorkItem { OrganizationId = OrganizationId };
        var abandonedLock = await handler.GetWorkItemLockAsync(workItem, TestCancellationToken);
        Assert.NotNull(abandonedLock);
        TimeProvider.Advance(_workItemQueueTimeout);
        await _budgetAlertService.EnqueueDueAlertAsync(organization);

        // Act
        var result = await _workItemJob.RunAsync(TestCancellationToken);

        // Assert
        Assert.True(result.IsSuccess);
        AssertEveryEligibleUserWasEmailedOnce();
    }

    [Theory]
    [InlineData(false, 1000)]
    [InlineData(true, 5000)]
    public async Task RunAsync_NoLongerDueWhenProcessed_SendsOnlyAfterItIsDueAgain(bool enabled, int maxEventsPerMonth)
    {
        // Arrange
        var organization = await GetOrganizationAsync();
        await _budgetAlertService.EnqueueDueAlertAsync(organization);
        await SaveOrganizationAsync(organization, enabled, maxEventsPerMonth);

        // Act
        var skippedResult = await _workItemJob.RunAsync(TestCancellationToken);
        int emailsWhileNotDue = _mailer.OrganizationBudgetAlertCalls.Count;
        await SaveOrganizationAsync(organization, enabled: true, maxEventsPerMonth: 1000);
        await _budgetAlertService.EnqueueDueAlertAsync(organization);
        var sentResult = await _workItemJob.RunAsync(TestCancellationToken);

        // Assert
        Assert.True(skippedResult.IsSuccess);
        Assert.Equal(0, emailsWhileNotDue);
        Assert.True(sentResult.IsSuccess);
        AssertEveryEligibleUserWasEmailedOnce();
    }

    private void AssertEveryEligibleUserWasEmailedOnce()
    {
        Assert.Equal(Enumerable.Range(1, EligibleUserCount).Select(GetUserId), _mailer.OrganizationBudgetAlertCalls.Select(call => call.UserId).Order());
    }

    private async Task<Organization> GetOrganizationAsync()
    {
        var organization = await _organizationRepository.GetByIdAsync(OrganizationId);
        Assert.NotNull(organization);
        return organization;
    }

    private Task SaveOrganizationAsync(Organization organization, bool enabled, int maxEventsPerMonth)
    {
        organization.BudgetAlertSettings = organization.BudgetAlertSettings! with { Enabled = enabled };
        organization.MaxEventsPerMonth = maxEventsPerMonth;
        return _organizationRepository.SaveAsync(organization, o => o.ImmediateConsistency().Cache());
    }

    private User CreateUser(int number, string organizationId, bool isVerified, bool notificationsEnabled)
    {
        var user = GetService<UserData>().GenerateUser(id: GetUserId(number), organizationId: organizationId, emailAddress: $"member-{number}@example.org");
        user.IsEmailAddressVerified = isVerified;
        if (!isVerified)
            user.ResetVerifyEmailAddressTokenAndExpiration(TimeProvider);

        user.EmailNotificationsEnabled = notificationsEnabled;
        return user;
    }

    private static string GetUserId(int number) => $"664ec4c1f12e4f2b7a0d33{number:D2}";
}
