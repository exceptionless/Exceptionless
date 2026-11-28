using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Repositories.Queries;
using Exceptionless.Core.Utility;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Repositories;
using Foundatio.Repositories.Options;
using Foundatio.Serializer;
using Xunit;

namespace Exceptionless.Tests.Repositories;

public sealed class StackRepositoryTests : IntegrationTestsBase
{
    private readonly InMemoryCacheClient _cache;
    private readonly ITextSerializer _serializer;
    private readonly StackData _stackData;
    private readonly IStackRepository _repository;

    public StackRepositoryTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _cache = GetService<ICacheClient>() as InMemoryCacheClient ?? throw new InvalidOperationException();
        _serializer = GetService<ITextSerializer>();
        _stackData = GetService<StackData>();
        _repository = GetService<IStackRepository>();
    }

    protected override async Task ResetDataAsync()
    {
        await base.ResetDataAsync();
        var service = GetService<SampleDataService>();
        await service.CreateDataAsync();
    }

    [Fact]
    public async Task CanGetSoftDeletedStack()
    {
        var stack = _stackData.GenerateSampleStack();
        stack.IsDeleted = true;

        await _repository.AddAsync(stack, o => o.ImmediateConsistency());

        var actual = await _repository.GetByIdAsync(stack.Id, o => o.Cache("test"));
        Assert.Null(actual);

        actual = await _repository.GetByIdAsync(stack.Id, o => o.Cache("test").IncludeSoftDeletes());
        Assert.NotNull(actual);
    }

    [Fact]
    public async Task CanGetNonExistentStack()
    {
        var stack = await _repository.GetByIdAsync(TestConstants.StackId, o => o.Cache("test"));
        Assert.Null(stack);
    }

    [Fact]
    public async Task CanGetByStatus()
    {
        var organizationRepository = GetService<IOrganizationRepository>();
        var organization = await organizationRepository.GetByIdAsync(TestConstants.OrganizationId);
        Assert.NotNull(organization);

        await _stackData.CreateSearchDataAsync(true);

        var appFilter = new AppFilter(organization);
        var stackIds = await _repository.GetIdsByQueryAsync(q => q.AppFilter(appFilter).FilterExpression("status:open OR status:regressed").DateRange(DateTime.UtcNow.AddDays(-5), DateTime.UtcNow), o => o.PageLimit(o.GetMaxLimit()));
        Assert.Equal(2, stackIds.Total);
    }

    [Fact]
    public async Task CanGetByStackHashAsync()
    {
        long count = _cache.Count;
        long hits = _cache.Hits;
        long misses = _cache.Misses;

        var stack = await _repository.AddAsync(_stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, dateFixed: DateTime.UtcNow.SubtractMonths(1)), o => o.Cache());
        Assert.NotNull(stack?.Id);
        Assert.Equal(count + 2, _cache.Count);
        Assert.Equal(hits, _cache.Hits);
        Assert.Equal(misses, _cache.Misses);

        var result = await _repository.GetStackBySignatureHashAsync(stack.ProjectId, stack.SignatureHash);
        JsonAssert.AssertJsonEquivalent(_serializer.SerializeToString(stack), _serializer.SerializeToString(result));
        Assert.Equal(count + 2, _cache.Count);
        Assert.Equal(hits + 1, _cache.Hits);
        Assert.Equal(misses, _cache.Misses);
    }

    [Fact]
    public async Task CanGetByFixedAsync()
    {
        var stack = await _repository.AddAsync(_stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId), o => o.ImmediateConsistency());

        var results = await _repository.FindAsync(q => q.FilterExpression("fixed:true"));
        Assert.NotNull(results);
        Assert.Equal(0, results.Total);

        results = await _repository.FindAsync(q => q.FilterExpression("fixed:false"));
        Assert.NotNull(results);
        Assert.Equal(1, results.Total);
        Assert.False(results.Documents.Single().Status == StackStatus.Regressed);
        Assert.Null(results.Documents.Single().DateFixed);

        stack.MarkFixed(null, TimeProvider);
        await _repository.SaveAsync(stack, o => o.ImmediateConsistency());

        results = await _repository.FindAsync(q => q.FilterExpression("fixed:true"));
        Assert.NotNull(results);
        Assert.Equal(1, results.Total);
        Assert.False(results.Documents.Single().Status == StackStatus.Regressed);
        Assert.NotNull(results.Documents.Single().DateFixed);

        results = await _repository.FindAsync(q => q.FilterExpression("fixed:false"));
        Assert.NotNull(results);
        Assert.Equal(0, results.Total);
    }

    [Fact]
    public async Task TryClaimNotificationAsync_WhenAStaleSaveRestoresTheFlag_ClearsItAgainWithoutClaiming()
    {
        // Arrange
        var stack = await AddPendingStackAsync();
        var stale = (await _repository.GetByIdAsync(stack.Id))!;
        bool claimed = await _repository.TryClaimNotificationAsync(stack, PendingStackNotification.New);

        // Act
        await _repository.SaveAsync(stale, o => o.ImmediateConsistency());
        bool restored = (await _repository.GetByIdAsync(stack.Id))!.IsNewNotificationPending;
        bool claimedAgain = await _repository.TryClaimNotificationAsync(stack, PendingStackNotification.New);

        // Assert
        Assert.True(claimed);
        Assert.True(restored);
        Assert.False(claimedAgain);
        Assert.False((await _repository.GetByIdAsync(stack.Id))!.IsNewNotificationPending);
    }

    [Fact]
    public async Task TryClaimNotificationAsync_ForALaterRegressionCycle_ClaimsEvenThoughAnEarlierCycleWasClaimed()
    {
        // Arrange
        var stack = await AddPendingStackAsync();
        stack.DateFixed = DateTime.UtcNow.AddDays(-2);
        await _repository.MarkAsRegressedAsync(stack, notificationPending: true);
        bool first = await _repository.TryClaimNotificationAsync(stack, PendingStackNotification.Regression);

        // Act: the stack is fixed again and regresses again. The new cycle is pending in Elasticsearch before anything else happens,
        // so a claim at that moment must not be blocked by the previous cycle's guard.
        stack.DateFixed = DateTime.UtcNow.AddDays(-1);
        await _repository.MarkAsRegressedAsync(stack, notificationPending: true);
        bool second = await _repository.TryClaimNotificationAsync(stack, PendingStackNotification.Regression);

        // Assert
        Assert.True(first);
        Assert.True(second);
    }

    [Fact]
    public async Task TryClaimNotificationAsync_WhenAStaleSaveRestoresARegressionFlag_DoesNotClaimTheSameCycleTwice()
    {
        // Arrange
        var stack = await AddPendingStackAsync();
        stack.DateFixed = DateTime.UtcNow.AddDays(-1);
        await _repository.MarkAsRegressedAsync(stack, notificationPending: true);
        var stale = (await _repository.GetByIdAsync(stack.Id))!;
        bool claimed = await _repository.TryClaimNotificationAsync(stack, PendingStackNotification.Regression);

        // Act
        await _repository.SaveAsync(stale, o => o.ImmediateConsistency());
        bool claimedAgain = await _repository.TryClaimNotificationAsync(stack, PendingStackNotification.Regression);

        // Assert
        Assert.True(claimed);
        Assert.False(claimedAgain);
    }

    [Fact]
    public async Task MarkAsRegressedAsync_WithStaleStack_ChangesOnlyTheStatusAndNotificationFlags()
    {
        // Arrange
        var stack = await AddPendingStackAsync();
        var stale = (await _repository.GetByIdAsync(stack.Id))!;
        await _repository.IncrementEventCounterAsync(stack.OrganizationId, stack.ProjectId, stack.Id, DateTime.UtcNow, DateTime.UtcNow, 5);

        // Act
        await _repository.MarkAsRegressedAsync(stale);

        // Assert
        var saved = (await _repository.GetByIdAsync(stack.Id))!;
        Assert.Equal(StackStatus.Regressed, saved.Status);
        Assert.Equal(5, saved.TotalOccurrences);
        Assert.False(saved.IsNewNotificationPending);
        Assert.False(saved.IsRegressionNotificationPending);
    }

    private async Task<Stack> AddPendingStackAsync()
    {
        var stack = await _repository.AddAsync(_stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId), o => o.ImmediateConsistency());
        stack.IsNewNotificationPending = true;
        return await _repository.SaveAsync(stack, o => o.ImmediateConsistency());
    }

    [Fact]
    public async Task ReleaseNotificationAsync_WhenCalledTwice_AllowsExactlyOneMoreClaim()
    {
        // Arrange
        var stack = await AddPendingStackAsync();
        var step = TimeSpan.FromMinutes(1);
        TimeProvider.Advance(step);

        // Act
        bool claimed = await _repository.TryClaimNotificationAsync(stack, PendingStackNotification.New);

        // Assert
        var afterClaim = await _repository.GetByIdAsync(stack.Id, o => o.Cache(false));
        Assert.True(claimed);
        Assert.NotNull(afterClaim);
        Assert.False(afterClaim.IsNewNotificationPending);
        Assert.Equal(TimeProvider.GetUtcNow().UtcDateTime, afterClaim.UpdatedUtc);

        for (int release = 0; release < 2; release++)
        {
            // Arrange
            TimeProvider.Advance(step);

            // Act
            await _repository.ReleaseNotificationAsync(stack, PendingStackNotification.New);

            // Assert
            var afterRelease = await _repository.GetByIdAsync(stack.Id, o => o.Cache(false));
            Assert.NotNull(afterRelease);
            Assert.True(afterRelease.IsNewNotificationPending);
            Assert.Equal(TimeProvider.GetUtcNow().UtcDateTime, afterRelease.UpdatedUtc);
        }

        // Arrange
        TimeProvider.Advance(step);
        var reclaimedUtc = TimeProvider.GetUtcNow().UtcDateTime;

        // Act
        bool reclaimed = await _repository.TryClaimNotificationAsync(stack, PendingStackNotification.New);
        TimeProvider.Advance(step);
        bool claimedAgain = await _repository.TryClaimNotificationAsync(stack, PendingStackNotification.New);

        // Assert
        var afterReclaim = await _repository.GetByIdAsync(stack.Id, o => o.Cache(false));
        Assert.True(reclaimed);
        Assert.False(claimedAgain);
        Assert.NotNull(afterReclaim);
        Assert.False(afterReclaim.IsNewNotificationPending);
        Assert.Equal(reclaimedUtc, afterReclaim.UpdatedUtc);
    }

    [Fact]
    public async Task CanMarkAsRegressedAsync()
    {
        // Arrange
        var dateFixed = TimeProvider.GetUtcNow().UtcDateTime.AddMonths(-1);
        var stack = await _repository.AddAsync(_stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, dateFixed: dateFixed), o => o.ImmediateConsistency());
        var previousStatus = stack.Status;
        var expectedUpdatedUtc = stack.UpdatedUtc.AddMinutes(1);
        TimeProvider.SetUtcNow(expectedUpdatedUtc);

        // Act
        await _repository.MarkAsRegressedAsync(stack);

        // Assert
        var regressed = await _repository.GetByIdAsync(stack.Id, o => o.Cache(false));
        Assert.NotNull(regressed);
        Assert.NotEqual(StackStatus.Regressed, previousStatus);
        Assert.Equal(StackStatus.Regressed, regressed.Status);
        Assert.Equal(dateFixed, regressed.DateFixed);
        Assert.Equal(expectedUpdatedUtc, regressed.UpdatedUtc);
    }

    [Fact]
    public async Task CanIncrementEventCounterAsync()
    {
        // Arrange
        var stack = await _repository.AddAsync(_stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId), o => o.ImmediateConsistency());
        var utcNow = TimeProvider.GetUtcNow().UtcDateTime;
        var updatedUtc = stack.UpdatedUtc;
        TimeProvider.SetUtcNow(updatedUtc.AddMinutes(-1));

        // Act
        await _repository.IncrementEventCounterAsync(stack.OrganizationId, stack.ProjectId, stack.Id, utcNow, utcNow, 1);

        // Assert
        Assert.Equal(0, stack.TotalOccurrences);
        Assert.True(stack.FirstOccurrence <= utcNow);
        Assert.True(stack.LastOccurrence <= utcNow);
        Assert.NotEqual(DateTime.MinValue, stack.CreatedUtc);
        Assert.NotEqual(DateTime.MinValue, stack.UpdatedUtc);
        Assert.Equal(stack.CreatedUtc, stack.UpdatedUtc);

        stack = await _repository.GetByIdAsync(stack.Id, o => o.Cache(false));
        Assert.NotNull(stack);
        Assert.Equal(1, stack.TotalOccurrences);
        Assert.Equal(utcNow, stack.FirstOccurrence);
        Assert.Equal(utcNow, stack.LastOccurrence);
        Assert.Equal(updatedUtc, stack.CreatedUtc);
        Assert.Equal(updatedUtc, stack.UpdatedUtc);

        // Arrange
        TimeProvider.Advance(TimeSpan.FromMinutes(2));
        var earlier = utcNow.AddDays(-1);

        // Act
        await _repository.IncrementEventCounterAsync(stack.OrganizationId, stack.ProjectId, stack.Id, earlier, earlier, 1);

        // Assert
        stack = await _repository.GetByIdAsync(stack.Id, o => o.Cache(false));
        Assert.NotNull(stack);
        Assert.Equal(2, stack.TotalOccurrences);
        Assert.Equal(earlier, stack.FirstOccurrence);
        Assert.Equal(utcNow, stack.LastOccurrence);
        Assert.Equal(TimeProvider.GetUtcNow().UtcDateTime, stack.UpdatedUtc);

        // Arrange
        var later = utcNow.AddDays(1);

        // Act
        await _repository.IncrementEventCounterAsync(stack.OrganizationId, stack.ProjectId, stack.Id, later, later, 1);

        // Assert
        stack = await _repository.GetByIdAsync(stack.Id, o => o.Cache(false));
        Assert.NotNull(stack);
        Assert.Equal(3, stack.TotalOccurrences);
        Assert.Equal(earlier, stack.FirstOccurrence);
        Assert.Equal(later, stack.LastOccurrence);
    }

    [Fact]
    public async Task SetEventCounterAsync_WhenIncomingValuesAreOlderOrLower_ShouldOnlyApplyMonotonicUpdates()
    {
        // Arrange
        var originalFirst = new DateTime(2026, 2, 15, 0, 0, 0, DateTimeKind.Utc);
        var originalLast = new DateTime(2026, 2, 16, 0, 0, 0, DateTimeKind.Utc);
        var stack = await _repository.AddAsync(_stackData.GenerateStack(
            generateId: true,
            organizationId: TestConstants.OrganizationId,
            projectId: TestConstants.ProjectId,
            utcFirstOccurrence: originalFirst,
            utcLastOccurrence: originalLast,
            totalOccurrences: 10), o => o.ImmediateConsistency());

        // Act
        await _repository.SetEventCounterAsync(
            stack.Id,
            originalFirst.AddDays(1),
            originalLast.AddDays(-1),
            5,
            sendNotifications: false);

        // Assert
        var unchanged = await _repository.GetByIdAsync(stack.Id, o => o.Cache(false));
        Assert.NotNull(unchanged);
        Assert.Equal(10, unchanged.TotalOccurrences);
        Assert.Equal(originalFirst, unchanged.FirstOccurrence);
        Assert.Equal(originalLast, unchanged.LastOccurrence);

        // Arrange
        TimeProvider.SetUtcNow(unchanged.UpdatedUtc.AddMinutes(-1));

        // Act
        await _repository.SetEventCounterAsync(
            stack.Id,
            originalFirst.AddDays(-1),
            originalLast.AddDays(1),
            15,
            sendNotifications: false);

        // Assert
        var updated = await _repository.GetByIdAsync(stack.Id, o => o.Cache(false));
        Assert.NotNull(updated);
        Assert.Equal(15, updated.TotalOccurrences);
        Assert.Equal(originalFirst.AddDays(-1), updated.FirstOccurrence);
        Assert.Equal(originalLast.AddDays(1), updated.LastOccurrence);
        Assert.Equal(unchanged.UpdatedUtc, updated.UpdatedUtc);

        // Arrange
        TimeProvider.Advance(TimeSpan.FromMinutes(2));

        // Act
        await _repository.SetEventCounterAsync(stack.Id, updated.FirstOccurrence, updated.LastOccurrence, 16, sendNotifications: false);

        // Assert
        updated = await _repository.GetByIdAsync(stack.Id, o => o.Cache(false));
        Assert.NotNull(updated);
        Assert.Equal(16, updated.TotalOccurrences);
        Assert.Equal(TimeProvider.GetUtcNow().UtcDateTime, updated.UpdatedUtc);
    }

    [Fact]
    public async Task CanFindManyAsync()
    {
        await _repository.AddAsync(_stackData.GenerateSampleStacks(), o => o.ImmediateConsistency());

        var stacks = await _repository.GetByOrganizationIdAsync(TestConstants.OrganizationId, o => o.PageNumber(1).PageLimit(1));
        Assert.NotNull(stacks);
        Assert.Equal(3, stacks.Total);
        Assert.Single(stacks.Documents);

        var stacks2 = await _repository.GetByOrganizationIdAsync(TestConstants.OrganizationId, o => o.PageNumber(2).PageLimit(1));
        Assert.NotNull(stacks);
        Assert.Single(stacks.Documents);

        Assert.NotEqual(stacks.Documents.First().Id, stacks2.Documents.First().Id);

        stacks = await _repository.GetByOrganizationIdAsync(TestConstants.OrganizationId);
        Assert.NotNull(stacks);
        Assert.Equal(3, stacks.Documents.Count);

        await _repository.RemoveAsync(stacks.Documents, o => o.ImmediateConsistency());
        Assert.Equal(0, await _repository.CountAsync());
    }

    [Fact]
    public async Task GetStacksForCleanupAsync()
    {
        var utcNow = DateTime.UtcNow;
        var openStack10DaysOldWithReference = _stackData.GenerateStack(id: TestConstants.StackId3, utcLastOccurrence: utcNow.SubtractDays(10), status: StackStatus.Open);
        openStack10DaysOldWithReference.References.Add("test");

        await _repository.AddAsync(
            new List<Stack>
            {
                _stackData.GenerateStack(id: TestConstants.StackId, utcLastOccurrence: utcNow.SubtractDays(5),
                    status: StackStatus.Open),
                _stackData.GenerateStack(id: TestConstants.StackId2, utcLastOccurrence: utcNow.SubtractDays(10),
                    status: StackStatus.Open),
                openStack10DaysOldWithReference,
                _stackData.GenerateStack(id: TestConstants.StackId4, utcLastOccurrence: utcNow.SubtractDays(10),
                    status: StackStatus.Fixed)
            }, o => o.ImmediateConsistency());

        var stacks = await _repository.GetStacksForCleanupAsync(TestConstants.OrganizationId, utcNow.SubtractDays(8));
        Assert.NotNull(stacks);
        Assert.Equal(1, stacks.Total);
        Assert.Single(stacks.Documents);
        Assert.Equal(TestConstants.StackId2, stacks.Documents.Single().Id);

        stacks = await _repository.GetStacksForCleanupAsync(TestConstants.OrganizationId, utcNow.SubtractDays(1));
        Assert.NotNull(stacks);
        Assert.Equal(2, stacks.Total);
        Assert.Equal(2, stacks.Documents.Count);
        Assert.NotNull(stacks.Documents.SingleOrDefault(s => String.Equals(s.Id, TestConstants.StackId)));
        Assert.NotNull(stacks.Documents.SingleOrDefault(s => String.Equals(s.Id, TestConstants.StackId2)));
    }
}
