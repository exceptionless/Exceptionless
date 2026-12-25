using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Services;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Queues;
using Xunit;

namespace Exceptionless.Tests.Services;

public sealed class BudgetAlertServiceTests : TestWithServices
{
    private readonly BudgetAlertService _budgetAlertService;
    private readonly InMemoryCacheClient _cache;
    private readonly IQueue<WorkItemData> _workItemQueue;

    public BudgetAlertServiceTests(ITestOutputHelper output) : base(output)
    {
        TimeProvider.SetUtcNow(new DateTime(2026, 5, 15, 12, 2, 0, DateTimeKind.Utc));
        _budgetAlertService = GetService<BudgetAlertService>();
        _cache = Assert.IsType<InMemoryCacheClient>(GetService<ICacheClient>());
        _workItemQueue = GetService<IQueue<WorkItemData>>();
    }

    [Theory]
    [InlineData(1000, 50, 500)]
    [InlineData(999, 50, 500)]
    [InlineData(1, 1, 1)]
    [InlineData(Int32.MaxValue, 99, 2126008811)]
    public void GetThresholdEventCount_PartialEvent_RoundsUp(int eventLimit, int threshold, int expected)
    {
        // Act
        int result = BudgetAlertService.GetThresholdEventCount(eventLimit, threshold);

        // Assert
        Assert.Equal(expected, result);
    }

    [Fact]
    public async Task EnqueueDueAlertsAsync_NoActiveMessageSubscriber_QueuesEachReachedThreshold()
    {
        // Arrange
        var organization = CreateOrganization(usage: 800, thresholds: [50, 80, 90]);

        // Act
        await _budgetAlertService.EnqueueDueAlertsAsync(organization);

        // Assert
        Assert.Equal(2, await GetEnqueuedCountAsync());
    }

    [Fact]
    public async Task EnqueueDueAlertsAsync_WorkItemLostBeforeDelivery_QueuesAgainUntilMarkedSent()
    {
        // Arrange
        var organization = CreateOrganization(usage: 500, thresholds: [50]);
        var alert = Assert.Single(await _budgetAlertService.GetDueAlertsAsync(organization));
        await _budgetAlertService.EnqueueDueAlertsAsync(organization);
        await _workItemQueue.DeleteQueueAsync();

        // Act
        await _budgetAlertService.EnqueueDueAlertsAsync(organization);
        long queuedAfterLoss = (await _workItemQueue.GetQueueStatsAsync()).Queued;
        await _budgetAlertService.MarkSentAsync(organization.Id, alert);
        await _budgetAlertService.EnqueueDueAlertsAsync(organization);
        long queuedAfterSent = (await _workItemQueue.GetQueueStatsAsync()).Queued;

        // Assert
        Assert.Equal(1, queuedAfterLoss);
        Assert.Equal(1, queuedAfterSent);
    }

    [Fact]
    public async Task EnqueueDueAlertsAsync_QueueUnavailable_DoesNotThrowAndRecoversOnNextCall()
    {
        // Arrange
        var organization = CreateOrganization(usage: 500, thresholds: [50]);
        using (_workItemQueue.Enqueuing.AddHandler((_, _) => throw new InvalidOperationException("Simulated queue failure.")))
            await _budgetAlertService.EnqueueDueAlertsAsync(organization);
        long enqueuedDuringFailure = await GetEnqueuedCountAsync();

        // Act
        await _budgetAlertService.EnqueueDueAlertsAsync(organization);

        // Assert
        Assert.Equal(0, enqueuedDuringFailure);
        Assert.Equal(1, await GetEnqueuedCountAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public async Task EnqueueDueAlertsAsync_AlertsNotEnabled_DoesNotUseCacheOrQueue(bool? enabled)
    {
        // Arrange
        var organization = CreateOrganization(usage: 1000, thresholds: [50]);
        organization.BudgetAlertSettings = enabled.HasValue ? organization.BudgetAlertSettings! with { Enabled = enabled.Value } : null;
        long cacheCalls = _cache.Calls;

        // Act
        await _budgetAlertService.EnqueueDueAlertsAsync(organization);

        // Assert
        Assert.Equal(cacheCalls, _cache.Calls);
        Assert.Equal(0, await GetEnqueuedCountAsync());
    }

    [Fact]
    public async Task GetDueAlertsAsync_UnlimitedPlan_ReturnsNone()
    {
        // Arrange
        var organization = CreateOrganization(usage: 1000, thresholds: [50]);
        organization.MaxEventsPerMonth = -1;

        // Act
        var alerts = await _budgetAlertService.GetDueAlertsAsync(organization);

        // Assert
        Assert.Empty(alerts);
    }

    [Fact]
    public async Task GetDueAlertsAsync_PlanAndThresholdsChangeMidMonth_UsesCurrentValuesAndNeverRepeatsSentThreshold()
    {
        // Arrange
        var organization = CreateOrganization(usage: 500, thresholds: [50]);
        await _budgetAlertService.MarkSentAsync(organization.Id, Assert.Single(await _budgetAlertService.GetDueAlertsAsync(organization)));

        // Act
        organization.MaxEventsPerMonth = 2000;
        var afterUpgrade = await _budgetAlertService.GetDueAlertsAsync(organization);
        organization.BudgetAlertSettings!.Thresholds.Add(25);
        var afterAddingThreshold = await _budgetAlertService.GetDueAlertsAsync(organization);
        organization.MaxEventsPerMonth = 600;
        organization.BudgetAlertSettings.Thresholds.Add(80);
        var afterDowngrade = await _budgetAlertService.GetDueAlertsAsync(organization);

        // Assert
        Assert.Empty(afterUpgrade);
        var added = Assert.Single(afterAddingThreshold);
        Assert.Equal(25, added.Threshold);
        Assert.Equal(2000, added.EventLimit);
        Assert.Equal(500, added.CurrentEventCount);
        Assert.Equal([25, 80], afterDowngrade.Select(alert => alert.Threshold).Order());
    }

    [Fact]
    public async Task GetDueAlertsAsync_NewMonth_IgnoresLastMonthsUsageAndSentMarker()
    {
        // Arrange
        TimeProvider.SetUtcNow(new DateTime(2026, 5, 31, 23, 57, 0, DateTimeKind.Utc));
        var organization = CreateOrganization(usage: 500, thresholds: [50]);
        await _budgetAlertService.MarkSentAsync(organization.Id, Assert.Single(await _budgetAlertService.GetDueAlertsAsync(organization)));
        TimeProvider.SetUtcNow(new DateTime(2026, 6, 1, 0, 1, 0, DateTimeKind.Utc));

        // Act
        var atMonthStart = await _budgetAlertService.GetDueAlertsAsync(organization);
        organization.GetCurrentUsage(TimeProvider).Total = 500;
        var afterReachingAgain = await _budgetAlertService.GetDueAlertsAsync(organization);

        // Assert
        Assert.Empty(atMonthStart);
        var alert = Assert.Single(afterReachingAgain);
        Assert.Equal(new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc), alert.MonthUtc);
    }

    private Organization CreateOrganization(int usage, SortedSet<int> thresholds)
    {
        var organization = new Organization
        {
            Id = "664ec4c1f12e4f2b7a0d3101",
            Name = "Budget",
            MaxEventsPerMonth = 1000,
            BudgetAlertSettings = new OrganizationBudgetAlertSettings { Enabled = true, Thresholds = thresholds }
        };
        organization.GetCurrentUsage(TimeProvider).Total = usage;
        return organization;
    }

    private async Task<long> GetEnqueuedCountAsync()
    {
        return (await _workItemQueue.GetQueueStatsAsync()).Enqueued;
    }
}
