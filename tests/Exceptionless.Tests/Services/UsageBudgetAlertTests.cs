using System.Collections.Concurrent;
using System.Diagnostics;
using Exceptionless.Core;
using Exceptionless.Core.Billing;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Messaging.Models;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Tests.Extensions;
using Foundatio.AsyncEx;
using Foundatio.Caching;
using Foundatio.Lock;
using Foundatio.Messaging;
using Foundatio.Repositories;
using Xunit;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace Exceptionless.Tests.Services;

public sealed partial class UsageServiceTests
{
    [Fact]
    public async Task IncrementTotalAsync_CrossingThreshold_PublishesAlertMessage()
    {
        // Arrange
        var messageBus = GetService<IMessageBus>();
        var countdown = new AsyncCountdownEvent(1);
        OrganizationBudgetAlert? alert = null;
        await messageBus.SubscribeAsync<OrganizationBudgetAlert>(a =>
        {
            alert = a;
            countdown.Signal();
        }, TestCancellationToken);

        var organization = new Organization
        {
            Name = "Test",
            MaxEventsPerMonth = 1000,
            PlanId = _plans.SmallPlan.Id,
            BudgetAlertSettings = new OrganizationBudgetAlertSettings { Enabled = true, Thresholds = new SortedSet<int> { 50 } }
        };
        organization.GetCurrentUsage(TimeProvider).Total = 480;
        organization = await _organizationRepository.AddAsync(organization, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());

        // Act
        await _usageService.GetEventsLeftAsync(organization.Id);
        await _usageService.IncrementTotalAsync(organization.Id, project.Id, 10);
        TimeProvider.Advance(TimeSpan.FromMinutes(15));
        await _usageService.IncrementTotalAsync(organization.Id, project.Id, 15);
        await countdown.WaitAsync(TimeSpan.FromSeconds(5));

        // Assert
        Assert.NotNull(alert);
        Assert.Equal(organization.Id, alert.OrganizationId);
        Assert.Equal(50, alert.Threshold);
        Assert.Equal(500, alert.ThresholdEventCount);
        Assert.Equal(1000, alert.EventLimit);
    }

    [Fact]
    public async Task IncrementTotalAsync_PublicationFails_RetriesReachedThresholdOnce()
    {
        // Arrange
        var publisher = new RetryBudgetPublisher();
        var service = new UsageService(_organizationRepository, _projectRepository, GetService<ICacheClient>(),
            publisher, _notificationService, TimeProvider, GetService<Microsoft.Extensions.Logging.ILoggerFactory>());
        var organization = await _organizationRepository.AddAsync(new Organization
        {
            Name = "Retry",
            MaxEventsPerMonth = 1000,
            PlanId = _plans.SmallPlan.Id,
            BudgetAlertSettings = new OrganizationBudgetAlertSettings { Enabled = true, Thresholds = [50] }
        }, options => options.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Budget", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks });

        // Act
        await service.IncrementTotalAsync(organization, project.Id, 500);
        await service.IncrementTotalAsync(organization, project.Id, 1);
        await service.IncrementTotalAsync(organization, project.Id, 1);

        // Assert
        Assert.Equal(2, publisher.Attempts);
        Assert.Equal(501, Assert.Single(publisher.Delivered).CurrentEventCount);
    }

    private sealed class RetryBudgetPublisher : IMessagePublisher
    {
        public int Attempts { get; private set; }
        public List<OrganizationBudgetAlert> Delivered { get; } = [];

        public Task PublishAsync(Type messageType, object message, MessageOptions? options = null, CancellationToken cancellationToken = default)
        {
            if (message is OrganizationBudgetAlert alert)
            {
                if (++Attempts == 1)
                    throw new InvalidOperationException("Budget message publication failed.");

                Delivered.Add(alert);
            }

            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task CheckBudgetAlertThresholdsAsync_ConcurrentCalls_PublishesAlertExactlyOnce()
    {
        // Regression: non-atomic get-then-set allowed two concurrent workers to both see the
        // key absent and both publish. The fix uses AddAsync (atomic) so only the worker
        // whose increment returns 1 sends the alert.
        // Arrange
        var messageBus = GetService<IMessageBus>();
        int alertCount = 0;
        var firstAlert = new AsyncCountdownEvent(1);
        await messageBus.SubscribeAsync<OrganizationBudgetAlert>(_ =>
        {
            int count = Interlocked.Increment(ref alertCount);
            if (count == 1) firstAlert.Signal();
        }, TestCancellationToken);

        var organization = new Organization
        {
            Name = "Test",
            MaxEventsPerMonth = 1000,
            PlanId = _plans.SmallPlan.Id,
            BudgetAlertSettings = new OrganizationBudgetAlertSettings { Enabled = true, Thresholds = new SortedSet<int> { 50 } }
        };
        organization.GetCurrentUsage(TimeProvider).Total = 490;
        organization = await _organizationRepository.AddAsync(organization, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());

        // Simulate concurrent workers by calling GetEventsLeftAsync + IncrementTotalAsync
        // concurrently. Both workers see usage crossing 50%; only one should publish the alert.
        // Act
        await _usageService.GetEventsLeftAsync(organization.Id);
        var tasks = Enumerable.Range(0, 5)
            .Select(_ => _usageService.IncrementTotalAsync(organization.Id, project.Id, 15))
            .ToArray();
        await Task.WhenAll(tasks);

        // Wait for the first (and only) alert, then give extra time for any duplicates.
        await firstAlert.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(300, TestCancellationToken);

        // Assert
        Assert.Equal(1, alertCount);
    }

    [Fact]
    public async Task IncrementTotalAsync_DisabledAlerts_DoNotPublishMessages()
    {
        // Arrange
        var messageBus = GetService<IMessageBus>();
        int alertCount = 0;
        await messageBus.SubscribeAsync<OrganizationBudgetAlert>(_ => { Interlocked.Increment(ref alertCount); }, TestCancellationToken);

        var organization = new Organization
        {
            Name = "Test",
            MaxEventsPerMonth = 1000,
            PlanId = _plans.SmallPlan.Id,
            BudgetAlertSettings = new OrganizationBudgetAlertSettings { Enabled = false, Thresholds = new SortedSet<int> { 50 } }
        };
        organization.GetCurrentUsage(TimeProvider).Total = 490;
        organization = await _organizationRepository.AddAsync(organization, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());

        // Act
        await _usageService.GetEventsLeftAsync(organization.Id);
        await _usageService.IncrementTotalAsync(organization.Id, project.Id, 100);

        await Task.Delay(200, TestCancellationToken);
        // Assert
        Assert.Equal(0, alertCount);
    }

    [Fact]
    public async Task IncrementTotalAsync_AllThresholds_AllFireOnce()
    {
        // Arrange
        var messageBus = GetService<IMessageBus>();
        var firedThresholds = new System.Collections.Concurrent.ConcurrentBag<int>();
        var countdown = new AsyncCountdownEvent(3);
        await messageBus.SubscribeAsync<OrganizationBudgetAlert>(a =>
        {
            firedThresholds.Add(a.Threshold);
            countdown.Signal();
        }, TestCancellationToken);

        var organization = new Organization
        {
            Name = "Test",
            MaxEventsPerMonth = 1000,
            PlanId = _plans.SmallPlan.Id,
            BudgetAlertSettings = new OrganizationBudgetAlertSettings { Enabled = true, Thresholds = new SortedSet<int> { 50, 80, 90 } }
        };
        organization = await _organizationRepository.AddAsync(organization, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());

        // Act
        await _usageService.GetEventsLeftAsync(organization.Id);
        await _usageService.IncrementTotalAsync(organization.Id, project.Id, 950);
        await countdown.WaitAsync(TimeSpan.FromSeconds(5));

        // Assert
        Assert.Equal(3, firedThresholds.Count);
        Assert.Contains(50, firedThresholds);
        Assert.Contains(80, firedThresholds);
        Assert.Contains(90, firedThresholds);
    }

    [Fact]
    public void GetBudgetThresholdEventCount_ExactPercentage_DoesNotRoundPastInteger()
    {
        // Arrange
        const int threshold = 7;

        // Act
        int freeCount = UsageService.GetBudgetThresholdEventCount(3000, threshold);
        int paidCount = UsageService.GetBudgetThresholdEventCount(75000, threshold);

        // Assert
        Assert.Equal(210, freeCount);
        Assert.Equal(5250, paidCount);
    }
}
