using Exceptionless.Core;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Messaging.Models;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Repositories.Configuration;
using Exceptionless.Core.Repositories.Queries;
using Exceptionless.Core.Utility;
using Exceptionless.Core.Validation;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Messaging;
using Foundatio.Queues;
using Foundatio.Repositories;
using Foundatio.Repositories.Models;
using Foundatio.Repositories.Options;
using Foundatio.Resilience;
using Foundatio.Serializer;
using Moq;
using Xunit;

namespace Exceptionless.Tests.Repositories;

public sealed class StackRepositoryTests : IntegrationTestsBase
{
    private readonly InMemoryCacheClient _cache;
    private readonly ScopedCacheClient _stackCache;
    private readonly ITextSerializer _serializer;
    private readonly StackData _stackData;
    private readonly IStackRepository _repository;

    public StackRepositoryTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _cache = GetService<ICacheClient>() as InMemoryCacheClient ?? throw new InvalidOperationException();
        _stackCache = new ScopedCacheClient(_cache, nameof(Stack));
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
        Assert.Equal(count + 3, _cache.Count);
        Assert.Equal(hits, _cache.Hits);
        Assert.Equal(misses, _cache.Misses);

        var result = await _repository.GetStackBySignatureHashAsync(stack.ProjectId, stack.SignatureHash);
        JsonAssert.AssertJsonEquivalent(_serializer.SerializeToString(stack), _serializer.SerializeToString(result));
        Assert.Equal(count + 3, _cache.Count);
        Assert.Equal(hits + 1, _cache.Hits);
        Assert.Equal(misses, _cache.Misses);
    }

    [Fact]
    public async Task GetStackBySignatureHashAsync_AnotherWorkerCachedThatThereIsNoStack_ReturnsNewStack()
    {
        // Arrange
        var stack = await _repository.AddAsync(_stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId), o => o.Cache());
        bool replaced = await _stackCache.ReplaceAsync<ICollection<FindHit<Stack>>>(StackRepository.GetStackSignatureCacheKey(stack), []);

        // Act
        var result = await _repository.GetStackBySignatureHashAsync(stack.ProjectId, stack.SignatureHash);

        // Assert
        Assert.True(replaced);
        Assert.Equal(stack.Id, result?.Id);
    }

    [Fact]
    public async Task GetStackBySignatureHashAsync_TagsChangedBeforeStackIsSearchable_ReturnsNewStack()
    {
        // Arrange
        var stack = await _repository.AddAsync(_stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId), o => o.Cache());
        string cacheKey = StackRepository.GetStackSignatureCacheKey(stack);
        stack.Tags.Add("new-tag");
        await _repository.UpdateTagsAsync(stack);
        bool isStackCached = await _stackCache.ExistsAsync(cacheKey);

        // Same as a search that does not find the stack yet.
        await _stackCache.SetAsync<ICollection<FindHit<Stack>>>(cacheKey, []);

        // Act
        var result = await _repository.GetStackBySignatureHashAsync(stack.ProjectId, stack.SignatureHash);

        // Assert
        Assert.False(isStackCached);
        Assert.Equal(stack.Id, result?.Id);
        Assert.Contains("new-tag", result!.Tags);
    }

    [Fact]
    public async Task GetStackBySignatureHashAsync_CachedMissOutlivesSignatureEntry_ReturnsNewStack()
    {
        // Arrange
        var stack = _stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId);
        string cacheKey = StackRepository.GetStackSignatureCacheKey(stack);
        await _repository.GetStackBySignatureHashAsync(stack.ProjectId, stack.SignatureHash);
        var cachedMiss = await _stackCache.GetAsync<ICollection<FindHit<Stack>>>(cacheKey);
        var expiresIn = await _stackCache.GetExpirationAsync(cacheKey);
        await _repository.AddAsync(stack, o => o.Cache());

        // Same as another worker that searched before the stack existed and caches its result last.
        TimeProvider.Advance(TimeSpan.FromSeconds(2));
        await _stackCache.SetAsync(cacheKey, cachedMiss.Value, expiresIn);
        TimeProvider.Advance(expiresIn!.Value - TimeSpan.FromSeconds(1));
        bool isMissCached = await _stackCache.ExistsAsync(cacheKey);

        // Act
        var result = await _repository.GetStackBySignatureHashAsync(stack.ProjectId, stack.SignatureHash);

        // Assert
        Assert.True(isMissCached);
        Assert.Equal(stack.Id, result?.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetStackBySignatureHashAsync_NewStackWasDeleted_ReturnsNull(bool softDelete)
    {
        // Arrange
        var stack = await _repository.AddAsync(_stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId), o => o.Cache());
        if (softDelete)
            await _repository.SoftDeleteAsync([stack]);
        else
            await _repository.RemoveAsync(stack, o => o.ImmediateConsistency());

        // Act
        var result = await _repository.GetStackBySignatureHashAsync(stack.ProjectId, stack.SignatureHash);
        var secondResult = await _repository.GetStackBySignatureHashAsync(stack.ProjectId, stack.SignatureHash);

        // Assert
        Assert.Null(result);
        Assert.Null(secondResult);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetStackBySignatureHashAsync_DeletedStackWasCachedAgain_ReturnsNullAfterCacheExpires(bool softDelete)
    {
        // Arrange
        var stack = await _repository.AddAsync(_stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId), o => o.Cache());
        string cacheKey = StackRepository.GetStackSignatureCacheKey(stack);
        var cachedBySignature = await _stackCache.GetAsync<ICollection<FindHit<Stack>>>(cacheKey);
        var cachedById = await _stackCache.GetAsync<ICollection<FindHit<Stack>>>(stack.Id);
        var expiresIn = await _stackCache.GetExpirationAsync(cacheKey);
        if (softDelete)
            await _repository.SoftDeleteAsync([stack]);
        else
            await _repository.RemoveAsync(stack, o => o.ImmediateConsistency());

        // Same as another worker that read the stack before it was deleted and caches its result last.
        TimeProvider.Advance(TimeSpan.FromSeconds(30));
        await _stackCache.SetAsync(cacheKey, cachedBySignature.Value, expiresIn);
        await _stackCache.SetAsync(stack.Id, cachedById.Value, expiresIn);

        // The entry with the id of the new stack still exists at this time.
        TimeProvider.Advance(expiresIn!.Value + TimeSpan.FromSeconds(1));
        bool isNewStackIdCached = await _stackCache.ExistsAsync($"{cacheKey}:new-stack-id");

        // Act
        var result = await _repository.GetStackBySignatureHashAsync(stack.ProjectId, stack.SignatureHash);

        // Assert
        Assert.True(cachedBySignature.HasValue);
        Assert.True(cachedById.HasValue);
        Assert.True(isNewStackIdCached);
        Assert.Null(result);
    }

    [Fact]
    public async Task GetStackBySignatureHashAsync_OldDeletedStackWithSameSignatureIsRemoved_ReturnsNewStack()
    {
        // Arrange
        var deletedStack = await _repository.AddAsync(_stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId), o => o.Cache());
        await _repository.SoftDeleteAsync([deletedStack]);
        var newStack = _stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId);
        newStack.SignatureHash = deletedStack.SignatureHash;
        await _repository.AddAsync(newStack, o => o.Cache());

        // Same as the cleanup job, which removes deleted stacks later.
        await _repository.RemoveAsync(deletedStack);

        // Act
        var result = await _repository.GetStackBySignatureHashAsync(newStack.ProjectId, newStack.SignatureHash);

        // Assert
        Assert.NotEqual(deletedStack.Id, newStack.Id);
        Assert.Equal(newStack.Id, result?.Id);
    }

    [Fact]
    public async Task GetStackBySignatureHashAsync_SignatureOfAnotherProject_ReturnsNull()
    {
        // Arrange
        var stack = await _repository.AddAsync(_stackData.GenerateStack(projectId: TestConstants.ProjectIdWithNoRoles, organizationId: TestConstants.OrganizationId), o => o.ImmediateConsistency());

        // Act
        var result = await _repository.GetStackBySignatureHashAsync(TestConstants.ProjectId, stack.SignatureHash);

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public async Task GetStackBySignatureHashAsync_StackAddedAfterItWasMissing_ReturnsNewStack()
    {
        // Arrange
        var stack = _stackData.GenerateStack(generateId: true, projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId);
        var stackBeforeAdd = await _repository.GetStackBySignatureHashAsync(stack.ProjectId, stack.SignatureHash);
        await _repository.AddAsync(stack, o => o.Cache());

        // Act
        var result = await _repository.GetStackBySignatureHashAsync(stack.ProjectId, stack.SignatureHash);

        // Assert
        Assert.Null(stackBeforeAdd);
        Assert.Equal(stack.Id, result?.Id);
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
    public async Task CanMarkAsRegressedAsync()
    {
        var stack = await _repository.AddAsync(_stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, dateFixed: DateTime.UtcNow.SubtractMonths(1)), o => o.ImmediateConsistency());
        Assert.NotNull(stack);
        Assert.False(stack.Status == StackStatus.Regressed);
        Assert.NotNull(stack.DateFixed);
        var updatedUtc = stack.UpdatedUtc;

        TimeProvider.Advance(TimeSpan.FromMinutes(1));
        await _repository.MarkAsRegressedAsync(stack);

        stack = await _repository.GetByIdAsync(stack.Id);
        Assert.NotNull(stack);
        Assert.True(stack.Status == StackStatus.Regressed);
        Assert.NotNull(stack.DateFixed);
        Assert.True(updatedUtc < stack.UpdatedUtc, $"Previous: {updatedUtc}, Current: {stack.UpdatedUtc}");
    }

    [Fact]
    public async Task CanIncrementEventCounterAsync()
    {
        var stack = await _repository.AddAsync(_stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId), o => o.ImmediateConsistency());
        Assert.NotNull(stack);
        Assert.Equal(0, stack.TotalOccurrences);
        Assert.True(stack.FirstOccurrence <= DateTime.UtcNow);
        Assert.True(stack.LastOccurrence <= DateTime.UtcNow);
        Assert.NotEqual(DateTime.MinValue, stack.CreatedUtc);
        Assert.NotEqual(DateTime.MinValue, stack.UpdatedUtc);
        Assert.Equal(stack.CreatedUtc, stack.UpdatedUtc);
        var updatedUtc = stack.UpdatedUtc;

        var utcNow = DateTime.UtcNow;
        await _repository.IncrementEventCounterAsync(TestConstants.OrganizationId, TestConstants.ProjectId, stack.Id, utcNow, utcNow, 1);

        stack = await _repository.GetByIdAsync(stack.Id);
        Assert.NotNull(stack);
        Assert.Equal(1, stack.TotalOccurrences);
        Assert.Equal(utcNow, stack.FirstOccurrence);
        Assert.Equal(utcNow, stack.LastOccurrence);
        Assert.Equal(updatedUtc, stack.CreatedUtc);
        Assert.True(updatedUtc.IsBefore(stack.UpdatedUtc), $"Previous {updatedUtc}, Current: {stack.UpdatedUtc}");

        await _repository.IncrementEventCounterAsync(TestConstants.OrganizationId, TestConstants.ProjectId, stack.Id, utcNow.SubtractDays(1), utcNow.SubtractDays(1), 1);

        stack = await _repository.GetByIdAsync(stack.Id);
        Assert.NotNull(stack);
        Assert.Equal(2, stack.TotalOccurrences);
        Assert.Equal(utcNow.SubtractDays(1), stack.FirstOccurrence);
        Assert.Equal(utcNow, stack.LastOccurrence);

        await _repository.IncrementEventCounterAsync(TestConstants.OrganizationId, TestConstants.ProjectId, stack.Id, utcNow.AddDays(1), utcNow.AddDays(1), 1);

        stack = await _repository.GetByIdAsync(stack.Id);
        Assert.NotNull(stack);
        Assert.Equal(3, stack.TotalOccurrences);
        Assert.Equal(utcNow.SubtractDays(1), stack.FirstOccurrence);
        Assert.Equal(utcNow.AddDays(1), stack.LastOccurrence);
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

        var unchanged = await _repository.GetByIdAsync(stack.Id);
        Assert.NotNull(unchanged);

        // Assert
        Assert.Equal(10, unchanged.TotalOccurrences);
        Assert.Equal(originalFirst, unchanged.FirstOccurrence);
        Assert.Equal(originalLast, unchanged.LastOccurrence);

        // Act
        await _repository.SetEventCounterAsync(
            stack.Id,
            originalFirst.AddDays(-1),
            originalLast.AddDays(1),
            15,
            sendNotifications: false);

        var updated = await _repository.GetByIdAsync(stack.Id);
        Assert.NotNull(updated);

        // Assert
        Assert.Equal(15, updated.TotalOccurrences);
        Assert.Equal(originalFirst.AddDays(-1), updated.FirstOccurrence);
        Assert.Equal(originalLast.AddDays(1), updated.LastOccurrence);
    }

    [Fact]
    public async Task SetEventCounterAsync_WhenStackWasDeleted_ReturnsFalse()
    {
        // Arrange
        var utcNow = TimeProvider.GetUtcNow().UtcDateTime;

        // Act
        bool repaired = await _repository.SetEventCounterAsync(TestConstants.InvalidStackId, utcNow, utcNow, 1);

        // Assert
        Assert.False(repaired);
    }

    [Fact]
    public async Task IncrementEventCounterAsync_NothingToCount_ReturnsFalse()
    {
        // Arrange
        var stack = await _repository.AddAsync(_stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, totalOccurrences: 1), o => o.ImmediateConsistency());

        // Act
        bool modified = await _repository.IncrementEventCounterAsync(stack.OrganizationId, stack.ProjectId, stack.Id, stack.FirstOccurrence, stack.LastOccurrence, 0);

        // Assert
        Assert.False(modified);
    }

    [Fact]
    public async Task IncrementEventCounterAsync_StackWasDeleted_ReturnsTrue()
    {
        // Arrange
        var utcNow = TimeProvider.GetUtcNow().UtcDateTime;

        // Act
        bool modified = await _repository.IncrementEventCounterAsync(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.InvalidStackId, utcNow, utcNow, 1);

        // Assert
        Assert.True(modified);
    }

    [Fact]
    public async Task TryClaimNotificationAsync_StackWasDeleted_ReturnsFalse()
    {
        // Arrange
        var stack = await AddPendingStackAsync();
        await _repository.RemoveAsync(stack, o => o.ImmediateConsistency());

        // Act
        bool claimed = await _repository.TryClaimNotificationAsync(stack, PendingStackNotification.New);

        // Assert
        Assert.False(claimed);
    }

    [Fact]
    public async Task TryClaimNotificationAsync_RegressionWithoutFixDate_ClaimsOnce()
    {
        // Arrange
        var stack = await AddPendingStackAsync();
        await _repository.MarkAsRegressedAsync(stack, notificationPending: true);

        // Act
        bool claimed = await _repository.TryClaimNotificationAsync(stack, PendingStackNotification.Regression);
        bool claimedAgain = await _repository.TryClaimNotificationAsync(stack, PendingStackNotification.Regression);

        // Assert
        Assert.True(claimed);
        Assert.False(claimedAgain);
    }

    [Theory]
    [InlineData(nameof(IStackRepository.ReleaseNotificationAsync))]
    [InlineData(nameof(IStackRepository.UpdateTagsAsync))]
    [InlineData(nameof(IStackRepository.MarkAsRegressedAsync))]
    [InlineData(nameof(IStackRepository.UpdateStateAsync))]
    public async Task UpdateStack_StackWasDeleted_DoesNotFailOrRestoreIt(string method)
    {
        // Arrange
        var stack = await AddPendingStackAsync();
        await _repository.RemoveAsync(stack, o => o.ImmediateConsistency());

        // Act
        await (method switch
        {
            nameof(IStackRepository.ReleaseNotificationAsync) => _repository.ReleaseNotificationAsync(stack, PendingStackNotification.New),
            nameof(IStackRepository.UpdateTagsAsync) => _repository.UpdateTagsAsync(stack),
            nameof(IStackRepository.MarkAsRegressedAsync) => _repository.MarkAsRegressedAsync(stack),
            nameof(IStackRepository.UpdateStateAsync) => _repository.UpdateStateAsync([stack]),
            _ => throw new ArgumentOutOfRangeException(nameof(method), method, null)
        });

        // Assert
        var saved = await _repository.GetByIdAsync(stack.Id, o => o.IncludeSoftDeletes());
        Assert.Null(saved);
    }

    [Fact]
    public async Task UpdateStateAsync_OneOfManyStacksWasDeleted_UpdatesTheOthers()
    {
        // Arrange
        var deleted = await _repository.AddAsync(_stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId), o => o.ImmediateConsistency());
        var stack = await _repository.AddAsync(_stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId), o => o.ImmediateConsistency());
        await _repository.RemoveAsync(deleted, o => o.ImmediateConsistency());
        deleted.Status = StackStatus.Ignored;
        stack.Status = StackStatus.Ignored;

        // Act
        await _repository.UpdateStateAsync([deleted, stack]);

        // Assert
        var ignored = await _repository.FindAsync(q => q.FilterExpression("status:ignored"));
        Assert.Equal(stack.Id, Assert.Single(ignored.Documents).Id);
    }

    [Fact]
    public async Task GetExpiredSnoozedStatuses_ExpiredActiveAndNoSnooze_ReturnsExpired()
    {
        // Arrange
        var utcNow = TimeProvider.GetUtcNow().UtcDateTime;
        var expired = _stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, status: StackStatus.Snoozed);
        expired.SnoozeUntilUtc = utcNow.AddMinutes(-1);
        var active = _stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, status: StackStatus.Snoozed);
        active.SnoozeUntilUtc = utcNow.AddMinutes(1);
        await _repository.AddAsync([expired, active, _stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId)], o => o.ImmediateConsistency());

        // Act
        var results = await _repository.GetExpiredSnoozedStatuses(utcNow);

        // Assert
        Assert.Equal(expired.Id, Assert.Single(results.Documents).Id);
    }

    [Fact]
    public async Task SoftDeleteByProjectIdAsync_ManyProjects_DeletesOnlyStacksOfTheProject()
    {
        // Arrange
        var stack = _stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId);
        var otherStack = _stackData.GenerateStack(projectId: TestConstants.ProjectIdWithNoRoles, organizationId: TestConstants.OrganizationId);
        await _repository.AddAsync([stack, otherStack], o => o.ImmediateConsistency());

        // Act
        long deleted = await _repository.SoftDeleteByProjectIdAsync(TestConstants.OrganizationId, TestConstants.ProjectId);

        // Assert
        var stacks = await _repository.GetByIdsAsync([stack.Id, otherStack.Id], o => o.IncludeSoftDeletes());
        Assert.Equal(1, deleted);
        Assert.True(stacks.Single(s => String.Equals(s.Id, stack.Id, StringComparison.Ordinal)).IsDeleted);
        Assert.False(stacks.Single(s => String.Equals(s.Id, otherStack.Id, StringComparison.Ordinal)).IsDeleted);
    }

    [Fact]
    public async Task IncrementEventCounterAsync_WhenClockIsBehind_KeepsNewerUpdatedUtc()
    {
        // Arrange
        var stack = await _repository.AddAsync(_stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId), o => o.ImmediateConsistency());
        TimeProvider.SetUtcNow(stack.UpdatedUtc.AddMinutes(-5));
        var occurrenceUtc = stack.LastOccurrence.AddMinutes(1);

        // Act
        bool modified = await _repository.IncrementEventCounterAsync(stack.OrganizationId, stack.ProjectId, stack.Id, occurrenceUtc, occurrenceUtc, 1);

        // Assert
        var saved = await _repository.GetByIdAsync(stack.Id, o => o.Cache(false));
        Assert.True(modified);
        Assert.NotNull(saved);
        Assert.Equal(1, saved.TotalOccurrences);
        Assert.Equal(occurrenceUtc, saved.LastOccurrence);
        Assert.Equal(stack.UpdatedUtc, saved.UpdatedUtc);
    }

    [Fact]
    public async Task UpdateStateAsync_WhenStateIsUnchanged_KeepsUpdatedUtc()
    {
        // Arrange
        var stack = await _repository.AddAsync(_stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId), o => o.ImmediateConsistency());
        TimeProvider.SetUtcNow(stack.UpdatedUtc.AddMinutes(5));

        // Act
        await _repository.UpdateStateAsync([stack]);

        // Assert
        var saved = await _repository.GetByIdAsync(stack.Id, o => o.Cache(false));
        Assert.NotNull(saved);
        Assert.Equal(stack.Status, saved.Status);
        Assert.Equal(stack.UpdatedUtc, saved.UpdatedUtc);
    }

    [Fact]
    public async Task UpdateStateAsync_WhenStatusChanges_IsSearchableImmediately()
    {
        // Arrange
        List<Stack> stacks = [
            _stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId),
            _stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId)
        ];
        await _repository.AddAsync(stacks, o => o.ImmediateConsistency());

        foreach (var stack in stacks)
            stack.Status = StackStatus.Ignored;

        // Act
        await _repository.UpdateStateAsync(stacks);

        // Assert
        var ignored = await _repository.FindAsync(q => q.FilterExpression("status:ignored"));
        Assert.Equal(2, ignored.Total);
    }

    [Fact]
    public async Task UpdateStateAsync_WhenStacksGetDifferentChanges_AppliesEachAndKeepsCounters()
    {
        // Arrange
        List<Stack> stacks = [
            _stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId),
            _stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId),
            _stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId)
        ];
        await _repository.AddAsync(stacks, o => o.ImmediateConsistency());
        var utcNow = TimeProvider.GetUtcNow().UtcDateTime;
        await _repository.IncrementEventCounterAsync(TestConstants.OrganizationId, TestConstants.ProjectId, stacks[0].Id, utcNow, utcNow, 5, sendNotifications: false);
        stacks[0].Status = StackStatus.Ignored;
        stacks[1].Status = StackStatus.Ignored;
        stacks[2].Status = StackStatus.Discarded;

        // Act
        await _repository.UpdateStateAsync(stacks);

        // Assert
        Assert.Equal(2, (await _repository.FindAsync(q => q.FilterExpression("status:ignored"))).Total);
        Assert.Equal(1, (await _repository.FindAsync(q => q.FilterExpression("status:discarded"))).Total);
        var counted = await _repository.GetByIdAsync(stacks[0].Id, o => o.Cache(false));
        Assert.NotNull(counted);
        Assert.Equal(stacks[0].TotalOccurrences + 5, counted.TotalOccurrences);
    }

    [Fact]
    public async Task UpdateStateAsync_WhenStatusCameFromAnEarlierStack_ClearsThePreviousStackId()
    {
        // Arrange
        var stack = _stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, status: StackStatus.Ignored);
        stack.PreviousStackId = TestConstants.StackId2;
        await _repository.AddAsync(stack, o => o.ImmediateConsistency());
        var added = await _repository.GetByIdAsync(stack.Id, o => o.Cache(false));

        // Act
        stack.SetStatus(StackStatus.Discarded);
        await _repository.UpdateStateAsync([stack]);

        // Assert
        Assert.Equal(TestConstants.StackId2, added?.PreviousStackId);
        var saved = await _repository.GetByIdAsync(stack.Id, o => o.Cache(false));
        Assert.NotNull(saved);
        Assert.Equal(StackStatus.Discarded, saved.Status);
        Assert.Null(saved.PreviousStackId);
    }

    [Fact]
    public async Task UpdateCriticalAsync_WhenStacksChange_PublishesTheChangeForTheirProject()
    {
        // Arrange
        List<Stack> stacks = [
            _stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId),
            _stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId)
        ];
        await _repository.AddAsync(stacks, o => o.ImmediateConsistency().Notifications(false));
        // Messages for an organization nobody is connected to are dropped before they reach the bus, so capture them before that.
        var messages = new System.Collections.Concurrent.ConcurrentQueue<EntityChanged>();
        var repository = (StackRepository)_repository;
        Func<object, BeforePublishEntityChangedEventArgs<Stack>, Task> capture = (_, args) =>
        {
            messages.Enqueue(args.Message);
            return Task.CompletedTask;
        };
        repository.BeforePublishEntityChanged.AddHandler(capture);
        foreach (var stack in stacks)
            stack.OccurrencesAreCritical = true;

        // Act
        try
        {
            await _repository.UpdateCriticalAsync(stacks);
        }
        finally
        {
            repository.BeforePublishEntityChanged.RemoveHandler(capture);
        }

        // Assert
        Assert.Equal(2, (await _repository.FindAsync(q => q.FilterExpression("critical:true"))).Total);
        var changed = Assert.Single(messages, m => m.Type == nameof(Stack));
        Assert.Equal(TestConstants.OrganizationId, changed.Data[ExtendedEntityChanged.KnownKeys.OrganizationId]);
        Assert.Equal(TestConstants.ProjectId, changed.Data[ExtendedEntityChanged.KnownKeys.ProjectId]);
        Assert.Null(changed.Id);
    }

    [Fact]
    public async Task SoftDeleteAsync_WhenStacksAreDeleted_IsSearchableImmediately()
    {
        // Arrange
        List<Stack> stacks = [
            _stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId),
            _stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId)
        ];
        await _repository.AddAsync(stacks, o => o.ImmediateConsistency());

        // Act
        await _repository.SoftDeleteAsync(stacks);

        // Assert
        Assert.Equal(0, await _repository.CountAsync());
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
    public async Task TryClaimFirstOccurrenceAsync_ReleasedStacksWithConcurrentCallers_ReturnsTrueOncePerStack()
    {
        // Arrange
        var first = await AddNewStackAsync();
        var second = await AddNewStackAsync();
        var notReleased = await AddNewStackAsync();
        await _repository.ReleaseFirstOccurrenceAsync([first, first, second]);

        // Act
        bool[] firstClaims = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => _repository.TryClaimFirstOccurrenceAsync(first)));
        bool secondClaim = await _repository.TryClaimFirstOccurrenceAsync(second);
        bool notReleasedClaim = await _repository.TryClaimFirstOccurrenceAsync(notReleased);

        // Assert
        Assert.Single(firstClaims, claimed => claimed);
        Assert.True(secondClaim);
        Assert.False(notReleasedClaim);
    }

    [Fact]
    public async Task ReleaseFirstOccurrenceAsync_ClaimedStackIsReleasedAgain_CanBeClaimedAgain()
    {
        // Arrange
        var stack = await AddNewStackAsync();
        await _repository.ReleaseFirstOccurrenceAsync([stack]);
        bool firstClaim = await _repository.TryClaimFirstOccurrenceAsync(stack);

        // Act
        await _repository.ReleaseFirstOccurrenceAsync([stack]);
        bool secondClaim = await _repository.TryClaimFirstOccurrenceAsync(stack);

        // Assert
        Assert.True(firstClaim);
        Assert.True(secondClaim);
    }

    [Fact]
    public async Task TryClaimFirstOccurrenceAsync_StackIsOlderThanOneDay_ReturnsFalse()
    {
        // Arrange
        var stack = await AddNewStackAsync();
        TimeProvider.Advance(TimeSpan.FromDays(1));
        await _repository.ReleaseFirstOccurrenceAsync([stack]);

        // Act
        bool claimed = await _repository.TryClaimFirstOccurrenceAsync(stack);

        // Assert
        Assert.False(claimed);
    }

    [Fact]
    public async Task TryClaimFirstOccurrenceAsync_CacheIsUnavailable_ReturnsFalseWithoutThrowing()
    {
        // Arrange
        var serviceProvider = GetService<IServiceProvider>();
        var cache = new Mock<ICacheClient>();
        cache.Setup(c => c.SetAllAsync(It.IsAny<IDictionary<string, bool>>(), It.IsAny<TimeSpan?>())).ThrowsAsync(new InvalidOperationException("The cache is unavailable."));
        cache.Setup(c => c.RemoveAsync(It.IsAny<string>())).ThrowsAsync(new InvalidOperationException("The cache is unavailable."));
        var options = GetService<AppOptions>();
        var workItemQueue = GetService<IQueue<WorkItemData>>();
        var messageBus = GetService<IMessageBus>();
        var resiliencePolicyProvider = GetService<IResiliencePolicyProvider>();
        var validator = GetService<MiniValidationValidator>();
        using var configuration = new ExceptionlessElasticConfiguration(options, workItemQueue, cache.Object, messageBus, serviceProvider, _serializer, TimeProvider, resiliencePolicyProvider, Log);
        var repository = new StackRepository(configuration, validator, options);
        var stack = _stackData.GenerateStack(generateId: true, projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId);
        stack.CreatedUtc = TimeProvider.GetUtcNow().UtcDateTime;

        // Act
        // A failing cache must not stop events from being saved or retried.
        await repository.ReleaseFirstOccurrenceAsync([stack]);
        bool claimed = await repository.TryClaimFirstOccurrenceAsync(stack);

        // Assert
        Assert.False(claimed);
        cache.VerifyAll();
    }

    [Theory]
    [InlineData(1, 5, 5, 5)]
    [InlineData(2, 5, 0, 10)]
    [InlineData(2, -5, -5, 10)]
    [InlineData(2, 15, 0, 15)]
    public async Task UpdateFirstOccurrenceDateAsync_StackHasOccurrences_KeepsDatesOfOtherCountedEvents(int totalOccurrences, int occurrenceMinutes, int expectedFirstMinutes, int expectedLastMinutes)
    {
        // Arrange
        var startUtc = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        var stack = _stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, totalOccurrences: totalOccurrences, utcFirstOccurrence: startUtc, utcLastOccurrence: startUtc.AddMinutes(10));
        await _repository.AddAsync(stack, o => o.ImmediateConsistency());

        // Act
        await _repository.UpdateFirstOccurrenceDateAsync(stack, startUtc.AddMinutes(occurrenceMinutes));
        var saved = await _repository.GetByIdAsync(stack.Id);

        // Assert
        Assert.NotNull(saved);
        Assert.Equal((startUtc.AddMinutes(expectedFirstMinutes), startUtc.AddMinutes(expectedLastMinutes)), (saved.FirstOccurrence, saved.LastOccurrence));
        Assert.Equal((saved.FirstOccurrence, saved.LastOccurrence), (stack.FirstOccurrence, stack.LastOccurrence));
        Assert.Equal(totalOccurrences, saved.TotalOccurrences);
    }

    [Fact]
    public async Task UpdateFirstOccurrenceDateAsync_StackWasDeleted_DoesNotThrow()
    {
        // Arrange
        var stack = await AddNewStackAsync();
        await _repository.RemoveAsync(stack, o => o.ImmediateConsistency());

        // Act
        await _repository.UpdateFirstOccurrenceDateAsync(stack, stack.FirstOccurrence.AddMinutes(1));

        // Assert
        Assert.Null(await _repository.GetByIdAsync(stack.Id));
    }

    private Task<Stack> AddNewStackAsync()
    {
        return _repository.AddAsync(_stackData.GenerateStack(projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId));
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
