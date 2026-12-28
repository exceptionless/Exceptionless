using System.Reflection;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Services;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Messaging;
using Moq;
using Xunit;

namespace Exceptionless.Tests.Services;

public sealed class ProjectIngestLimitTests : TestWithServices
{
    private readonly UsageService _usageService;
    private readonly ICacheClient _cache;

    public ProjectIngestLimitTests(ITestOutputHelper output) : base(output)
    {
        TimeProvider.SetUtcNow(new DateTimeOffset(2026, 8, 15, 12, 0, 0, TimeSpan.Zero));
        _usageService = GetService<UsageService>();
        _cache = GetService<ICacheClient>();
    }

    [Theory]
    [InlineData(ProjectIngestLimitType.Fixed, 500, null, 1000, 500)]
    [InlineData(ProjectIngestLimitType.Fixed, 5000, null, 1000, 1000)]
    [InlineData(ProjectIngestLimitType.Fixed, 500, null, -1, 500)]
    [InlineData(ProjectIngestLimitType.Fixed, null, null, 1000, null)]
    [InlineData(ProjectIngestLimitType.PercentOfOrganizationLimit, null, 25.5, 1000, 255)]
    [InlineData(ProjectIngestLimitType.PercentOfOrganizationLimit, null, 0.1, 100, 1)]
    [InlineData(ProjectIngestLimitType.PercentOfOrganizationLimit, null, 100.0, Int32.MaxValue, Int32.MaxValue)]
    [InlineData(ProjectIngestLimitType.PercentOfOrganizationLimit, null, 50.0, -1, null)]
    [InlineData(ProjectIngestLimitType.PercentOfOrganizationLimit, null, null, 1000, null)]
    public void GetEventLimit_ForEachType_NeverExceedsTheOrganizationLimit(ProjectIngestLimitType type, int? fixedLimit, double? percent, int organizationLimit, int? expected)
    {
        // Arrange
        var limit = new ProjectIngestLimit { Type = type, FixedLimit = fixedLimit, PercentOfOrganizationLimit = (decimal?)percent };

        // Act
        int? actual = limit.GetEventLimit(organizationLimit);

        // Assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task ReserveProjectEventsAsync_WhenNoCapApplies_NeverTouchesTheCache()
    {
        // Arrange
        var strictCache = new Mock<ICacheClient>(MockBehavior.Strict);
        var usageService = CreateUsageService(strictCache.Object);
        var percentCap = new ProjectIngestLimit { Type = ProjectIngestLimitType.PercentOfOrganizationLimit, PercentOfOrganizationLimit = 50 };

        // Act
        var uncapped = await usageService.ReserveProjectEventsAsync(CreateOrganization(100), CreateProject(null), "post", 5, isRedelivery: true);
        await usageService.ReleaseProjectEventsAsync(uncapped, 5);
        var unlimited = await usageService.ReserveProjectEventsAsync(CreateOrganization(-1), CreateProject(percentCap), "post", 5, isRedelivery: true);
        await usageService.ReleaseProjectEventsAsync(unlimited, 5);

        // Assert
        Assert.Equal(5, uncapped.EventCount);
        Assert.Equal(5, unlimited.EventCount);
        Assert.Empty(strictCache.Invocations);
    }

    [Fact]
    public async Task ReserveProjectEventsAsync_WhenWorkersRaceForTheCap_AdmitsExactlyTheCap()
    {
        // Arrange
        var organization = CreateOrganization(1000);
        var cache = AtomicCacheProxy.Create(_cache);
        var firstWorker = CreateUsageService(cache);
        var secondWorker = CreateUsageService(cache);

        // Act
        var reservations = await Task.WhenAll(Enumerable.Range(0, 50).Select(index => Task.Run(() =>
            (index % 2 == 0 ? firstWorker : secondWorker).ReserveProjectEventsAsync(organization, CreateProject(100), $"post-{index}", 3))));

        // Assert
        Assert.Equal(100, reservations.Sum(reservation => reservation.EventCount));
    }

    [Fact]
    public async Task ReserveProjectEventsAsync_WhenAPostIsRedelivered_ReusesItsReservationAndReleasesItOnce()
    {
        // Arrange
        var organization = CreateOrganization(1000);
        var project = CreateProject(10);
        var crashed = await _usageService.ReserveProjectEventsAsync(organization, project, "post", 8);

        // Act
        var redelivered = await _usageService.ReserveProjectEventsAsync(organization, project, "post", 8, isRedelivery: true);
        await _usageService.ReleaseProjectEventsAsync(redelivered, 5);
        await _usageService.ReleaseProjectEventsAsync(crashed, 0);
        var next = await _usageService.ReserveProjectEventsAsync(organization, project, "next", 10);

        // Assert
        Assert.Equal(8, redelivered.EventCount);
        Assert.Equal(5, next.EventCount);
    }

    [Fact]
    public async Task ReserveProjectEventsAsync_WhenTheCapOrPlanChangesMidMonth_CountsEverythingAcceptedThisMonth()
    {
        // Arrange
        var project = CreateProject(10);
        await AcceptAsync(CreateOrganization(100), project, "capped", 10);

        // Act
        project.IngestLimit = new ProjectIngestLimit { Type = ProjectIngestLimitType.Fixed, FixedLimit = 12 };
        int raised = await AcceptAsync(CreateOrganization(100), project, "raised", 5);

        project.IngestLimit.FixedLimit = 5;
        int lowered = await AcceptAsync(CreateOrganization(100), project, "lowered", 5);

        // The cap was removed for a while, or a worker that does not know about caps accepted these events.
        project.GetCurrentUsage(TimeProvider).Total = 40;
        project.IngestLimit = new ProjectIngestLimit { Type = ProjectIngestLimitType.PercentOfOrganizationLimit, PercentOfOrganizationLimit = 50 };
        int restored = await AcceptAsync(CreateOrganization(100), project, "restored", 20);
        int upgraded = await AcceptAsync(CreateOrganization(200), project, "upgraded", 80);

        // Assert
        Assert.Equal(2, raised);
        Assert.Equal(0, lowered);
        Assert.Equal(10, restored);
        Assert.Equal(50, upgraded);
    }

    [Fact]
    public async Task ReserveProjectEventsAsync_WhenANewMonthStarts_StartsOverAndIgnoresLateReleases()
    {
        // Arrange
        var organization = CreateOrganization(1000);
        var project = CreateProject(10);
        TimeProvider.SetUtcNow(new DateTimeOffset(2026, 8, 31, 23, 59, 0, TimeSpan.Zero));
        await _cache.SetAsync($"usage:limits:{organization.Id}", 1000);
        await _usageService.IncrementTotalAsync(organization.Id, project.Id, 4);
        var lastMonth = await _usageService.ReserveProjectEventsAsync(organization, project, "last-month", 6);

        // Act
        TimeProvider.SetUtcNow(new DateTimeOffset(2026, 9, 1, 0, 1, 0, TimeSpan.Zero));
        var thisMonth = await _usageService.ReserveProjectEventsAsync(organization, project, "this-month", 7);
        await _usageService.ReleaseProjectEventsAsync(lastMonth, 0);
        var next = await _usageService.ReserveProjectEventsAsync(organization, project, "next", 7);

        // Assert
        Assert.Equal(6, lastMonth.EventCount);
        Assert.Equal(7, thisMonth.EventCount);
        Assert.Equal(3, next.EventCount);
    }

    private async Task<int> AcceptAsync(Organization organization, Project project, string postId, int eventCount)
    {
        var reservation = await _usageService.ReserveProjectEventsAsync(organization, project, postId, eventCount);
        await _usageService.ReleaseProjectEventsAsync(reservation, reservation.EventCount);
        return reservation.EventCount;
    }

    private UsageService CreateUsageService(ICacheClient cache)
    {
        return new UsageService(null!, null!, cache, GetService<IMessagePublisher>(), GetService<NotificationService>(), GetService<BudgetAlertService>(), TimeProvider, Log);
    }

    private static Organization CreateOrganization(int maxEventsPerMonth)
    {
        return new Organization { Id = TestConstants.OrganizationId, Name = "Organization", MaxEventsPerMonth = maxEventsPerMonth };
    }

    private static Project CreateProject(int fixedLimit)
    {
        return CreateProject(new ProjectIngestLimit { Type = ProjectIngestLimitType.Fixed, FixedLimit = fixedLimit });
    }

    private static Project CreateProject(ProjectIngestLimit? ingestLimit)
    {
        return new Project { Id = TestConstants.ProjectId, OrganizationId = TestConstants.OrganizationId, Name = "Project", IngestLimit = ingestLimit };
    }

    /// <summary>
    /// Runs one cache call at a time, like Redis. Concurrent increments of the in-memory cache can lose updates.
    /// </summary>
    private class AtomicCacheProxy : DispatchProxy
    {
        private readonly Lock _lock = new();
        private ICacheClient _cache = null!;

        public static ICacheClient Create(ICacheClient cache)
        {
            var proxy = Create<ICacheClient, AtomicCacheProxy>();
            ((AtomicCacheProxy)(object)proxy)._cache = cache;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            lock (_lock)
            {
                object? result = targetMethod!.Invoke(_cache, args);
                (result as Task)?.Wait();
                return result;
            }
        }
    }
}
