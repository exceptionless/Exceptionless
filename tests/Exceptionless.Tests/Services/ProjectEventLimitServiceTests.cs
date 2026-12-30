using Exceptionless.Core.Billing;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Foundatio.Caching;
using Foundatio.Repositories;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Exceptionless.Tests.Services;

public sealed class ProjectEventLimitServiceTests : IntegrationTestsBase
{
    private readonly ProjectEventLimitService _projectEventLimitService;
    private readonly UsageService _usageService;
    private readonly IOrganizationRepository _organizationRepository;
    private readonly IProjectRepository _projectRepository;
    private readonly InMemoryCacheClient _cache;
    private readonly BillingPlans _plans;

    public ProjectEventLimitServiceTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        TimeProvider.SetUtcNow(new DateTime(2015, 2, 13, 0, 0, 0, DateTimeKind.Utc));
        _projectEventLimitService = GetService<ProjectEventLimitService>();
        _usageService = GetService<UsageService>();
        _organizationRepository = GetService<IOrganizationRepository>();
        _projectRepository = GetService<IProjectRepository>();
        _cache = (InMemoryCacheClient)GetService<ICacheClient>();
        _plans = GetService<BillingPlans>();
    }

    [Fact]
    public async Task ReserveAsync_ConcurrentPosts_ReservesExactlyTheLimit()
    {
        // Arrange
        var project = await CreateProjectAsync(maxEventsPerMonth: 100);
        var copies = await Task.WhenAll(Enumerable.Range(0, 50).Select(async _ => (await _projectRepository.GetByIdAsync(project.Id))!));

        // Act
        int[] reserved = await Task.WhenAll(copies
            .Select((copy, i) => Task.Run(() => _projectEventLimitService.ReserveAsync(copy, $"post-{i}", 3), TestCancellationToken)));

        // Assert
        Assert.Equal(100, reserved.Sum());
    }

    [Fact]
    public async Task ReserveAsync_AfterPostCompletes_ReturnsUnsavedEventsToTheLimit()
    {
        // Arrange
        var project = await CreateProjectAsync(maxEventsPerMonth: 10);
        int first = await _projectEventLimitService.ReserveAsync(project, "first", 8);
        int whileReserved = await _projectEventLimitService.ReserveAsync(project, "second", 8);

        // Act
        await _projectEventLimitService.CompleteAsync(project, "first", 3);
        int afterCompletion = await _projectEventLimitService.ReserveAsync(project, "third", 8);

        // Assert
        Assert.Equal(8, first);
        Assert.Equal(2, whileReserved);
        Assert.Equal(5, afterCompletion);
    }

    [Fact]
    public async Task ReserveAsync_WorkerDies_KeepsEventsForRedeliveryUntilReservationExpires()
    {
        // Arrange
        var project = await CreateProjectAsync(maxEventsPerMonth: 5);
        await _projectEventLimitService.ReserveAsync(project, "lost", 5);

        // Act
        int redelivered = await _projectEventLimitService.ReserveAsync(project, "lost", 5);
        int beforeExpiration = await _projectEventLimitService.ReserveAsync(project, "other", 5);
        TimeProvider.Advance(TimeSpan.FromMinutes(11));
        int afterExpiration = await _projectEventLimitService.ReserveAsync(project, "other", 5);

        // Assert
        Assert.Equal(5, redelivered);
        Assert.Equal(0, beforeExpiration);
        Assert.Equal(5, afterExpiration);
    }

    [Fact]
    public async Task ReserveAsync_CacheIsLost_ResumesFromSavedUsage()
    {
        // Arrange
        var project = await CreateProjectAsync(maxEventsPerMonth: 10);
        await SaveEventsAsync(project, "saved", 6);
        TimeProvider.Advance(TimeSpan.FromMinutes(5));
        await _usageService.SavePendingUsageAsync();
        await _cache.RemoveAllAsync();

        // Act
        int reserved = await _projectEventLimitService.ReserveAsync(project, "next", 10);

        // Assert
        Assert.Equal(4, reserved);
    }

    [Fact]
    public async Task ReserveAsync_LimitAddedWhilePostIsProcessed_CountsThePostOnceUsageIsSaved()
    {
        // Arrange
        var project = await CreateProjectAsync(maxEventsPerMonth: null);
        await _projectEventLimitService.ReserveAsync(project, "in progress", 8);
        var limitedProject = await SetLimitAsync(project.Id, 10);
        await _projectEventLimitService.ReserveAsync(limitedProject, "after the change", 1);
        await _projectEventLimitService.CompleteAsync(limitedProject, "after the change", 0);
        await _projectEventLimitService.CompleteAsync(project, "in progress", 8);
        await _usageService.IncrementTotalAsync(project.OrganizationId, project.Id, 8);

        // Act
        TimeProvider.Advance(TimeSpan.FromMinutes(5));
        await _usageService.SavePendingUsageAsync();
        limitedProject = (await _projectRepository.GetByIdAsync(project.Id))!;
        int reserved = await _projectEventLimitService.ReserveAsync(limitedProject, "next", 10);

        // Assert
        Assert.Equal(2, reserved);
    }

    [Theory]
    [InlineData(20, 14)]
    [InlineData(8, 2)]
    [InlineData(5, 0)]
    public async Task ReserveAsync_LimitChangedMidMonth_KeepsCountingAcceptedEvents(int newLimit, int expected)
    {
        // Arrange
        var project = await CreateProjectAsync(maxEventsPerMonth: 10);
        await SaveEventsAsync(project, "saved", 6);
        project = await SetLimitAsync(project.Id, newLimit);

        // Act
        int reserved = await _projectEventLimitService.ReserveAsync(project, "next", 100);

        // Assert
        Assert.Equal(expected, reserved);
    }

    [Fact]
    public async Task ReserveAsync_NoLimit_DoesNotUseCache()
    {
        // Arrange
        var project = await CreateProjectAsync(maxEventsPerMonth: null);
        long cacheCalls = _cache.Calls;

        // Act
        int reserved = await _projectEventLimitService.ReserveAsync(project, "post", 100);
        await _projectEventLimitService.CompleteAsync(project, "post", 100);

        // Assert
        Assert.Equal(100, reserved);
        Assert.Equal(cacheCalls, _cache.Calls);
    }

    [Fact]
    public async Task ReserveAsync_MonthRollsOver_StartsAtZeroAndCountsPostsCompletedAfterMidnight()
    {
        // Arrange
        TimeProvider.SetUtcNow(new DateTime(2015, 2, 28, 23, 58, 0, DateTimeKind.Utc));
        var project = await CreateProjectAsync(maxEventsPerMonth: 10);
        await SaveEventsAsync(project, "february", 8);
        await _projectEventLimitService.ReserveAsync(project, "midnight", 2);

        // Act
        TimeProvider.Advance(TimeSpan.FromMinutes(3));
        await _projectEventLimitService.CompleteAsync(project, "midnight", 2);
        await _usageService.IncrementTotalAsync(project.OrganizationId, project.Id, 2);
        int reserved = await _projectEventLimitService.ReserveAsync(project, "march", 10);

        // Assert
        Assert.Equal(8, reserved);
    }

    [Fact]
    public async Task ReserveAsync_PostFromLastMonthIsStillInProgress_KeepsItsReservation()
    {
        // Arrange
        TimeProvider.SetUtcNow(new DateTime(2015, 2, 28, 23, 58, 0, DateTimeKind.Utc));
        var project = await CreateProjectAsync(maxEventsPerMonth: 10);
        await SaveEventsAsync(project, "february", 8);
        await _projectEventLimitService.ReserveAsync(project, "midnight", 2);

        // Act
        TimeProvider.Advance(TimeSpan.FromMinutes(3));
        int whileInProgress = await _projectEventLimitService.ReserveAsync(project, "march", 10);
        await _projectEventLimitService.CompleteAsync(project, "march", whileInProgress);
        await _projectEventLimitService.CompleteAsync(project, "midnight", 2);
        int afterCompletion = await _projectEventLimitService.ReserveAsync(project, "next", 10);

        // Assert
        Assert.Equal(8, whileInProgress);
        Assert.Equal(0, afterCompletion);
    }

    [Fact]
    public async Task ReserveAsync_WorkerClockIsBehindInNewMonth_DoesNotCountLastMonthsEvents()
    {
        // Arrange
        var newMonthUtc = new DateTime(2015, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        TimeProvider.SetUtcNow(newMonthUtc.AddMinutes(-10));
        var project = await CreateProjectAsync(maxEventsPerMonth: 10);
        await SaveEventsAsync(project, "february", 8);
        TimeProvider.Advance(TimeSpan.FromMinutes(5));
        await _usageService.SavePendingUsageAsync();
        project = (await _projectRepository.GetByIdAsync(project.Id))!;
        TimeProvider.SetUtcNow(newMonthUtc.AddMilliseconds(-5));
        var serviceProvider = GetService<IServiceProvider>();
        var aheadTimeProvider = new FakeTimeProvider(newMonthUtc);
        var aheadUsageService = ActivatorUtilities.CreateInstance<UsageService>(serviceProvider, aheadTimeProvider);
        var aheadProjectEventLimitService = ActivatorUtilities.CreateInstance<ProjectEventLimitService>(serviceProvider, aheadUsageService, aheadTimeProvider);
        await aheadProjectEventLimitService.ReserveAsync(project, "march", 1);

        // Act
        int behind = await _projectEventLimitService.ReserveAsync(project, "behind", 1);
        TimeProvider.SetUtcNow(newMonthUtc.AddSeconds(1));
        int reserved = await _projectEventLimitService.ReserveAsync(project, "next", 10);

        // Assert
        Assert.Equal(8, project.GetUsage(newMonthUtc.AddMonths(-1)).Total);
        Assert.Equal(1, behind);
        Assert.Equal(8, reserved);
    }

    [Theory]
    [InlineData(13)]
    [InlineData(28)] // The month is over when its usage is saved.
    public async Task SavePendingUsageAsync_ProjectWithLimit_RecordsTheProjectsLimit(int dayOfMonth)
    {
        // Arrange
        TimeProvider.SetUtcNow(new DateTime(2015, 2, dayOfMonth, 23, 57, 0, DateTimeKind.Utc));
        var project = await CreateProjectAsync(maxEventsPerMonth: 10);
        await SaveEventsAsync(project, "post", 6);

        // Act
        TimeProvider.Advance(TimeSpan.FromMinutes(5));
        await _usageService.SavePendingUsageAsync();

        // Assert
        var usage = Assert.Single((await _projectRepository.GetByIdAsync(project.Id))!.Usage);
        Assert.Equal(10, usage.Limit);
        Assert.Equal(6, usage.Total);
    }

    private async Task SaveEventsAsync(Project project, string postId, int eventCount)
    {
        Assert.Equal(eventCount, await _projectEventLimitService.ReserveAsync(project, postId, eventCount));
        await _projectEventLimitService.CompleteAsync(project, postId, eventCount);
        await _usageService.IncrementTotalAsync(project.OrganizationId, project.Id, eventCount);
    }

    private async Task<Project> SetLimitAsync(string projectId, int maxEventsPerMonth)
    {
        var project = (await _projectRepository.GetByIdAsync(projectId))!;
        project.MaxEventsPerMonth = maxEventsPerMonth;
        return await _projectRepository.SaveAsync(project, o => o.ImmediateConsistency().Cache());
    }

    private async Task<Project> CreateProjectAsync(int? maxEventsPerMonth)
    {
        var organization = await _organizationRepository.AddAsync(new Organization { Name = "Test", MaxEventsPerMonth = 750, PlanId = _plans.SmallPlan.Id }, o => o.ImmediateConsistency().Cache());
        return await _projectRepository.AddAsync(new Project
        {
            Name = "Test",
            OrganizationId = organization.Id,
            NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks,
            MaxEventsPerMonth = maxEventsPerMonth
        }, o => o.ImmediateConsistency().Cache());
    }
}
