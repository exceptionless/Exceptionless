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

    [Fact]
    public async Task EnqueueDueAlertAsync_WorkItemLostBeforeDelivery_QueuesAgainUntilMarkedSent()
    {
        // Arrange
        var organization = CreateOrganization(usage: 500, thresholds: [50]);
        var alert = await _budgetAlertService.GetDueAlertAsync(organization);
        Assert.NotNull(alert);
        await _budgetAlertService.EnqueueDueAlertAsync(organization);
        await _workItemQueue.DeleteQueueAsync();

        // Act
        await _budgetAlertService.EnqueueDueAlertAsync(organization);
        long queuedAfterLoss = (await _workItemQueue.GetQueueStatsAsync()).Queued;
        await _budgetAlertService.MarkSentAsync(organization.Id, alert);
        await _budgetAlertService.EnqueueDueAlertAsync(organization);
        long queuedAfterSent = (await _workItemQueue.GetQueueStatsAsync()).Queued;

        // Assert
        Assert.Equal(1, queuedAfterLoss);
        Assert.Equal(1, queuedAfterSent);
    }

    [Fact]
    public async Task EnqueueDueAlertAsync_QueueUnavailable_DoesNotThrowAndRecoversOnNextCall()
    {
        // Arrange
        var organization = CreateOrganization(usage: 500, thresholds: [50]);
        using (_workItemQueue.Enqueuing.AddHandler((_, _) =>
        {
            throw new InvalidOperationException("Simulated queue failure.");
        }))
        {
            await _budgetAlertService.EnqueueDueAlertAsync(organization);
        }

        long enqueuedDuringFailure = await GetEnqueuedCountAsync();

        // Act
        await _budgetAlertService.EnqueueDueAlertAsync(organization);

        // Assert
        Assert.Equal(0, enqueuedDuringFailure);
        Assert.Equal(1, await GetEnqueuedCountAsync());
    }

    [Fact]
    public async Task EnqueueDueAlertAsync_NoThresholds_DoesNotUseCacheOrQueue()
    {
        // Arrange
        var organization = CreateOrganization(usage: 1000, thresholds: []);
        long cacheCalls = _cache.Calls;

        // Act
        await _budgetAlertService.EnqueueDueAlertAsync(organization);

        // Assert
        Assert.Equal(cacheCalls, _cache.Calls);
        Assert.Equal(0, await GetEnqueuedCountAsync());
    }

    [Fact]
    public async Task GetDueAlertAsync_UnlimitedPlan_ReturnsNull()
    {
        // Arrange
        var organization = CreateOrganization(usage: 1000, thresholds: [50]);
        organization.MaxEventsPerMonth = -1;

        // Act
        var alert = await _budgetAlertService.GetDueAlertAsync(organization);

        // Assert
        Assert.Null(alert);
    }

    [Fact]
    public async Task GetDueAlertAsync_AllowanceRaisedAfterAlert_SendsAgainWhenTheNewAllowanceReachesTheThreshold()
    {
        // Arrange
        var organization = CreateOrganization(usage: 800, thresholds: [80]);
        await SendDueAlertAsync(organization);

        // Act
        organization.MaxEventsPerMonth = 50_000_000;
        organization.GetCurrentUsage(TimeProvider).Total = 39_999_999;
        var belowThreshold = await _budgetAlertService.GetDueAlertAsync(organization);
        organization.GetCurrentUsage(TimeProvider).Total = 40_000_000;
        var atThreshold = await _budgetAlertService.GetDueAlertAsync(organization);
        await _budgetAlertService.MarkSentAsync(organization.Id, atThreshold!);
        var afterSent = await _budgetAlertService.GetDueAlertAsync(organization);

        // Assert
        Assert.Null(belowThreshold);
        Assert.Equal((80, 50_000_000), (atThreshold?.Threshold, atThreshold?.EventLimit));
        Assert.Null(afterSent);
    }

    [Theory]
    [InlineData(900)]
    [InlineData(1050)]
    [InlineData(2000)]
    public async Task GetDueAlertAsync_AllowanceChangesToThresholdPassedBeforeLastAlert_ReturnsNull(int maxEventsPerMonth)
    {
        // Arrange
        var organization = CreateOrganization(usage: 850, thresholds: [25, 80]);
        await SendDueAlertAsync(organization);

        // Act
        organization.MaxEventsPerMonth = maxEventsPerMonth;
        var alert = await _budgetAlertService.GetDueAlertAsync(organization);

        // Assert
        Assert.Null(alert);
    }

    [Fact]
    public async Task GetDueAlertAsync_LoweredAllowancePutsUsageOverHigherThreshold_SendsHigherThreshold()
    {
        // Arrange
        var organization = CreateOrganization(usage: 850, thresholds: [80, 90]);
        await SendDueAlertAsync(organization);

        // Act
        organization.MaxEventsPerMonth = 900;
        var alert = await _budgetAlertService.GetDueAlertAsync(organization);

        // Assert
        Assert.Equal(90, alert?.Threshold);
    }

    [Fact]
    public async Task GetDueAlertAsync_ThresholdsChangeAfterAlert_SendsOnlyThresholdsReachedLater()
    {
        // Arrange
        var organization = CreateOrganization(usage: 850, thresholds: [50, 80]);
        var highest = await _budgetAlertService.GetDueAlertAsync(organization);
        await SendDueAlertAsync(organization);

        // Act
        organization.BudgetAlertThresholds = [25, 50, 90];
        var afterChange = await _budgetAlertService.GetDueAlertAsync(organization);
        organization.GetCurrentUsage(TimeProvider).Total = 900;
        var afterMoreUsage = await _budgetAlertService.GetDueAlertAsync(organization);

        // Assert
        Assert.Equal(80, highest?.Threshold);
        Assert.Null(afterChange);
        Assert.Equal(90, afterMoreUsage?.Threshold);
    }

    [Fact]
    public async Task GetDueAlertAsync_NewMonth_IgnoresLastMonthsUsageAndSentMarker()
    {
        // Arrange
        TimeProvider.SetUtcNow(new DateTime(2026, 5, 31, 23, 57, 0, DateTimeKind.Utc));
        var organization = CreateOrganization(usage: 500, thresholds: [50]);
        await SendDueAlertAsync(organization);
        TimeProvider.SetUtcNow(new DateTime(2026, 6, 1, 0, 1, 0, DateTimeKind.Utc));

        // Act
        var atMonthStart = await _budgetAlertService.GetDueAlertAsync(organization);
        organization.GetCurrentUsage(TimeProvider).Total = 500;
        var afterReachingAgain = await _budgetAlertService.GetDueAlertAsync(organization);

        // Assert
        Assert.Null(atMonthStart);
        Assert.Equal(new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc), afterReachingAgain?.MonthUtc);
    }

    private Organization CreateOrganization(int usage, SortedSet<int> thresholds)
    {
        var organization = new Organization
        {
            Id = "664ec4c1f12e4f2b7a0d3101",
            Name = "Budget",
            MaxEventsPerMonth = 1000,
            BudgetAlertThresholds = thresholds
        };
        organization.GetCurrentUsage(TimeProvider).Total = usage;
        return organization;
    }

    private async Task SendDueAlertAsync(Organization organization)
    {
        var alert = await _budgetAlertService.GetDueAlertAsync(organization);
        Assert.NotNull(alert);
        await _budgetAlertService.MarkSentAsync(organization.Id, alert);
    }

    private async Task<long> GetEnqueuedCountAsync()
    {
        return (await _workItemQueue.GetQueueStatsAsync()).Enqueued;
    }
}
