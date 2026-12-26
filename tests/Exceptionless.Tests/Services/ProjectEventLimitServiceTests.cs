using Exceptionless.Core.Billing;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Foundatio.Caching;
using Foundatio.Repositories;
using Xunit;

namespace Exceptionless.Tests.Services;

public sealed class ProjectEventLimitServiceTests : IntegrationTestsBase
{
    private readonly ProjectEventLimitService _projectEventLimitService;
    private readonly UsageService _usageService;
    private readonly IOrganizationRepository _organizationRepository;
    private readonly IProjectRepository _projectRepository;
    private readonly ICacheClient _cache;
    private readonly BillingPlans _plans;

    public ProjectEventLimitServiceTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        TimeProvider.SetUtcNow(new DateTime(2015, 2, 13, 0, 0, 0, DateTimeKind.Utc));
        _projectEventLimitService = GetService<ProjectEventLimitService>();
        _usageService = GetService<UsageService>();
        _organizationRepository = GetService<IOrganizationRepository>();
        _projectRepository = GetService<IProjectRepository>();
        _cache = GetService<ICacheClient>();
        _plans = GetService<BillingPlans>();
    }

    [Fact]
    public async Task ReserveAsync_ConcurrentPosts_ReservesExactlyTheLimit()
    {
        // Arrange
        var project = await CreateProjectAsync(maxEventsPerMonth: 100);

        // Act
        int[] reserved = await Task.WhenAll(Enumerable.Range(0, 50)
            .Select(i => Task.Run(() => _projectEventLimitService.ReserveAsync(project, $"post-{i}", 3), TestCancellationToken)));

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

    private async Task<Project> CreateProjectAsync(int maxEventsPerMonth)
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
