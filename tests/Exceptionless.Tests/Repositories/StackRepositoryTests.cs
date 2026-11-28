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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReleaseNotificationAsync_OnlyUpdatesTimestampWhenRestoringFlag(bool alreadyReleased)
    {
        // Arrange
        var stack = await AddPendingStackAsync();
        await _repository.TryClaimNotificationAsync(stack, PendingStackNotification.New);
        if (alreadyReleased)
            await _repository.ReleaseNotificationAsync(stack, PendingStackNotification.New);

        var before = (await _repository.GetByIdAsync(stack.Id, o => o.Cache(false)))!;
        var releaseUtc = before.UpdatedUtc.AddMinutes(1);
        TimeProvider.SetUtcNow(releaseUtc);

        // Act
        await _repository.ReleaseNotificationAsync(stack, PendingStackNotification.New);

        // Assert
        var released = (await _repository.GetByIdAsync(stack.Id, o => o.Cache(false)))!;
        Assert.True(released.IsNewNotificationPending);
        Assert.Equal(alreadyReleased ? before.UpdatedUtc : releaseUtc, released.UpdatedUtc);
    }

    [Fact]
    public async Task TryClaimNotificationAsync_AfterTwoReleases_AllowsExactlyOneMoreClaim()
    {
        // Arrange
        var stack = await AddPendingStackAsync();
        await _repository.TryClaimNotificationAsync(stack, PendingStackNotification.New);
        await _repository.ReleaseNotificationAsync(stack, PendingStackNotification.New);
        await _repository.ReleaseNotificationAsync(stack, PendingStackNotification.New);
        TimeProvider.Advance(TimeSpan.FromMinutes(1));
        var claimUtc = TimeProvider.GetUtcNow().UtcDateTime;

        // Act
        bool claimed = await _repository.TryClaimNotificationAsync(stack, PendingStackNotification.New);
        TimeProvider.Advance(TimeSpan.FromMinutes(1));
        bool claimedAgain = await _repository.TryClaimNotificationAsync(stack, PendingStackNotification.New);

        // Assert
        var saved = (await _repository.GetByIdAsync(stack.Id, o => o.Cache(false)))!;
        Assert.True(claimed);
        Assert.False(claimedAgain);
        Assert.False(saved.IsNewNotificationPending);
        Assert.Equal(claimUtc, saved.UpdatedUtc);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateStateAsync_OnlyUpdatesTimestampWhenStatusChanges(bool alreadyFixed)
    {
        // Arrange
        var stack = await AddPendingStackAsync();
        stack.MarkFixed(null, TimeProvider);
        if (alreadyFixed)
            await _repository.UpdateStateAsync([stack]);

        var before = (await _repository.GetByIdAsync(stack.Id, o => o.Cache(false)))!;
        var updateUtc = before.UpdatedUtc.AddMinutes(1);
        TimeProvider.SetUtcNow(updateUtc);

        // Act
        await _repository.UpdateStateAsync([stack]);

        // Assert
        var saved = (await _repository.GetByIdAsync(stack.Id, o => o.Cache(false)))!;
        Assert.Equal(stack.Status, saved.Status);
        Assert.Equal(stack.DateFixed, saved.DateFixed);
        Assert.Equal(alreadyFixed ? before.UpdatedUtc : updateUtc, saved.UpdatedUtc);
    }

    [Theory]
    [InlineData(0, 1, -1, 1, 1)]
    [InlineData(1, -1, 1, -1, 0)]
    [InlineData(1, 1, 1, 0, 1)]
    public async Task IncrementEventCounterAsync_UpdatesCountAndOccurrenceRangeWithoutRewindingTimestamp(
        int initialCount, int eventDay, int clockMinutes, int expectedFirstDay, int expectedLastDay)
    {
        // Arrange
        var baseline = TimeProvider.GetUtcNow().UtcDateTime;
        var stack = await _repository.AddAsync(_stackData.GenerateStack(
            organizationId: TestConstants.OrganizationId, projectId: TestConstants.ProjectId,
            utcFirstOccurrence: baseline, utcLastOccurrence: baseline, totalOccurrences: initialCount));
        var eventUtc = baseline.AddDays(eventDay);
        TimeProvider.SetUtcNow(stack.UpdatedUtc.AddMinutes(clockMinutes));

        // Act
        bool modified = await _repository.IncrementEventCounterAsync(stack.OrganizationId, stack.ProjectId, stack.Id, eventUtc, eventUtc, 1);

        // Assert
        var saved = (await _repository.GetByIdAsync(stack.Id, o => o.Cache(false)))!;
        Assert.True(modified);
        Assert.Equal(initialCount + 1, saved.TotalOccurrences);
        Assert.Equal(baseline.AddDays(expectedFirstDay), saved.FirstOccurrence);
        Assert.Equal(baseline.AddDays(expectedLastDay), saved.LastOccurrence);
        Assert.Equal(stack.CreatedUtc, saved.CreatedUtc);
        Assert.Equal(stack.UpdatedUtc.AddMinutes(Math.Max(0, clockMinutes)), saved.UpdatedUtc);
    }

    [Fact]
    public async Task SetEventCounterAsync_WhenStackWasDeleted_ReturnsFalse()
    {
        // Arrange
        string missingId = TestConstants.InvalidStackId;
        var now = TimeProvider.GetUtcNow().UtcDateTime;

        // Act
        bool repaired = await _repository.SetEventCounterAsync(missingId, now, now, 1);

        // Assert
        Assert.False(repaired);
    }

    [Theory]
    [InlineData(5, 1, false)]
    [InlineData(15, -1, true)]
    [InlineData(15, 1, true)]
    public async Task SetEventCounterAsync_AppliesOnlyNewInformation(int count, int clockMinutes, bool expectChange)
    {
        // Arrange
        var first = TimeProvider.GetUtcNow().UtcDateTime.AddDays(-3);
        var last = first.AddDays(2);
        var stack = await _repository.AddAsync(_stackData.GenerateStack(
            organizationId: TestConstants.OrganizationId, projectId: TestConstants.ProjectId,
            utcFirstOccurrence: first, utcLastOccurrence: last, totalOccurrences: 10));
        var incomingFirst = first.AddDays(expectChange ? -1 : 1);
        var incomingLast = last.AddDays(expectChange ? 1 : -1);
        TimeProvider.SetUtcNow(stack.UpdatedUtc.AddMinutes(clockMinutes));

        // Act
        bool modified = await _repository.SetEventCounterAsync(stack.Id, incomingFirst, incomingLast, count, sendNotifications: false);

        // Assert
        var saved = (await _repository.GetByIdAsync(stack.Id, o => o.Cache(false)))!;
        Assert.Equal(expectChange, modified);
        Assert.Equal(expectChange ? count : 10, saved.TotalOccurrences);
        Assert.Equal(expectChange ? incomingFirst : first, saved.FirstOccurrence);
        Assert.Equal(expectChange ? incomingLast : last, saved.LastOccurrence);
        Assert.Equal(expectChange && clockMinutes > 0 ? TimeProvider.GetUtcNow().UtcDateTime : stack.UpdatedUtc, saved.UpdatedUtc);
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
