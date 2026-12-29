using System.Reflection;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Repositories;
using Foundatio.Repositories.Utility;
using Moq;
using Xunit;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace Exceptionless.Tests.Services;

public class StackServiceTests : IntegrationTestsBase
{
    private readonly ICacheClient _cache;
    private readonly StackData _stackData;
    private readonly StackService _stackService;
    private readonly IStackRepository _stackRepository;

    public StackServiceTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        Log.SetLogLevel<StackService>(LogLevel.Trace);
        _cache = GetService<ICacheClient>();
        _stackData = GetService<StackData>();
        _stackService = GetService<StackService>();
        _stackRepository = GetService<IStackRepository>();
    }

    [Fact]
    public async Task IncrementUsage_OnlyChangeCache()
    {
        var stack = await _stackRepository.AddAsync(_stackData.GenerateStack(id: TestConstants.StackId, projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId), o => o.ImmediateConsistency());

        // Assert stack state in elasticsearch before increment usage
        Assert.Equal(0, stack.TotalOccurrences);
        Assert.True(stack.FirstOccurrence <= DateTime.UtcNow);
        Assert.True(stack.LastOccurrence <= DateTime.UtcNow);

        // Assert state in cache before increment usage
        Assert.Equal(DateTime.MinValue, await _cache.GetUnixTimeMillisecondsAsync(StackService.GetStackOccurrenceMinDateCacheKey(stack.Id)));
        Assert.Equal(DateTime.MinValue, await _cache.GetUnixTimeMillisecondsAsync(StackService.GetStackOccurrenceMaxDateCacheKey(stack.Id)));
        Assert.Equal(0, await _cache.GetAsync<long>(StackService.GetStackOccurrenceCountCacheKey(stack.Id), 0));
        var occurrenceSet = await _cache.GetListAsync<StackUsageKey>(StackService.GetStackOccurrenceSetCacheKey());
        Assert.True(occurrenceSet.IsNull || !occurrenceSet.HasValue || occurrenceSet.Value.Count == 0);

        var firstUtcNow = DateTime.UtcNow.Floor(TimeSpan.FromMilliseconds(1));
        await _stackService.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, stack.Id, firstUtcNow, firstUtcNow, 1);
        await RefreshDataAsync();

        // Assert stack state has no change after increment usage
        stack = await _stackRepository.GetByIdAsync(TestConstants.StackId);
        Assert.NotNull(stack);
        Assert.Equal(0, stack.TotalOccurrences);
        Assert.True(stack.FirstOccurrence <= DateTime.UtcNow);
        Assert.True(stack.LastOccurrence <= DateTime.UtcNow);

        // Assert state in cache has been changed after increment usage
        Assert.Equal(firstUtcNow, await _cache.GetUnixTimeMillisecondsAsync(StackService.GetStackOccurrenceMinDateCacheKey(stack.Id)));
        Assert.Equal(firstUtcNow, await _cache.GetUnixTimeMillisecondsAsync(StackService.GetStackOccurrenceMaxDateCacheKey(stack.Id)));
        Assert.Equal(1, await _cache.GetAsync<long>(StackService.GetStackOccurrenceCountCacheKey(stack.Id), 0));
        occurrenceSet = await _cache.GetListAsync<StackUsageKey>(StackService.GetStackOccurrenceSetCacheKey());
        Assert.Single(occurrenceSet.Value);

        var secondUtcNow = DateTime.UtcNow.Floor(TimeSpan.FromMilliseconds(1));
        await _stackService.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, stack.Id, secondUtcNow, secondUtcNow, 2);

        // Assert state in cache has been changed after increment usage again
        Assert.Equal(firstUtcNow, await _cache.GetUnixTimeMillisecondsAsync(StackService.GetStackOccurrenceMinDateCacheKey(stack.Id)));
        Assert.Equal(secondUtcNow, await _cache.GetUnixTimeMillisecondsAsync(StackService.GetStackOccurrenceMaxDateCacheKey(stack.Id)));
        Assert.Equal(3, await _cache.GetAsync<long>(StackService.GetStackOccurrenceCountCacheKey(stack.Id), 0));
        occurrenceSet = await _cache.GetListAsync<StackUsageKey>(StackService.GetStackOccurrenceSetCacheKey());
        Assert.Single(occurrenceSet.Value);
    }

    [Fact]
    public async Task IncrementUsageConcurrently()
    {
        var stack = await _stackRepository.AddAsync(_stackData.GenerateStack(id: TestConstants.StackId, projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId));
        var stack2 = await _stackRepository.AddAsync(_stackData.GenerateStack(id: TestConstants.StackId2, projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId));

        DateTime? minOccurrenceDate = null, maxOccurrenceDate = null;
        var tasks = new List<Task>();
        for (int i = 0; i < 10; i++)
        {
            tasks.Add(IncrementUsageBatch());
        }
        await Task.WhenAll(tasks);

        // Assert stack state has no change after increment usage
        stack = await _stackRepository.GetByIdAsync(TestConstants.StackId);
        Assert.NotNull(stack);
        Assert.Equal(0, stack.TotalOccurrences);
        Assert.True(stack.FirstOccurrence <= DateTime.UtcNow);
        Assert.True(stack.LastOccurrence <= DateTime.UtcNow);

        // Assert state in cache has been changed after increment usage
        Assert.Equal(minOccurrenceDate, await _cache.GetUnixTimeMillisecondsAsync(StackService.GetStackOccurrenceMinDateCacheKey(stack.Id)));
        Assert.Equal(maxOccurrenceDate, await _cache.GetUnixTimeMillisecondsAsync(StackService.GetStackOccurrenceMaxDateCacheKey(stack.Id)));
        Assert.Equal(100, await _cache.GetAsync<long>(StackService.GetStackOccurrenceCountCacheKey(stack.Id), 0));

        stack2 = await _stackRepository.GetByIdAsync(TestConstants.StackId2);
        Assert.NotNull(stack2);
        Assert.Equal(0, stack2.TotalOccurrences);
        Assert.True(stack2.FirstOccurrence <= DateTime.UtcNow);
        Assert.True(stack2.LastOccurrence <= DateTime.UtcNow);

        // Assert state in cache has been changed after increment usage
        Assert.Equal(minOccurrenceDate, await _cache.GetUnixTimeMillisecondsAsync(StackService.GetStackOccurrenceMinDateCacheKey(stack2.Id)));
        Assert.Equal(maxOccurrenceDate, await _cache.GetUnixTimeMillisecondsAsync(StackService.GetStackOccurrenceMaxDateCacheKey(stack2.Id)));
        Assert.Equal(200, await _cache.GetAsync<long>(StackService.GetStackOccurrenceCountCacheKey(stack2.Id), 0));

        var occurrenceSet = await _cache.GetListAsync<StackUsageKey>(StackService.GetStackOccurrenceSetCacheKey());
        Assert.Equal(2, occurrenceSet.Value.Count);

        async Task IncrementUsageBatch()
        {
            for (int i = 0; i < 10; i++)
            {
                var utcNow = DateTime.UtcNow.Floor(TimeSpan.FromMilliseconds(1));
                minOccurrenceDate ??= utcNow;
                maxOccurrenceDate = utcNow;

                await _stackService.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, stack.Id, utcNow, utcNow, 1);
                await _stackService.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, stack2.Id, utcNow, utcNow, 2);
            }
        }
    }

    [Fact]
    public async Task CanSaveStackUsage()
    {
        var stack = await _stackRepository.AddAsync(_stackData.GenerateStack(id: TestConstants.StackId, projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId));

        var utcNow = DateTime.UtcNow.Floor(TimeSpan.FromMilliseconds(1));
        DateTime minOccurrenceDate = utcNow.AddMinutes(-1), maxOccurrenceDate = utcNow;
        await _stackService.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, stack.Id, minOccurrenceDate, maxOccurrenceDate, 10);

        await _stackService.SaveStackUsagesAsync(false, TestCancellationToken);

        // Assert state in cache after save stack usage
        Assert.Equal(0, await _cache.GetAsync<long>(StackService.GetStackOccurrenceCountCacheKey(stack.Id), 0));

        // Assert stack state after save stack usage
        stack = await _stackRepository.GetByIdAsync(TestConstants.StackId);
        Assert.NotNull(stack);
        Assert.Equal(10, stack.TotalOccurrences);
        Assert.Equal(minOccurrenceDate, stack.FirstOccurrence);
        Assert.Equal(maxOccurrenceDate, stack.LastOccurrence);
    }

    [Fact]
    public async Task SaveStackUsagesAsync_ManyStacks_SavesEachStackOnce()
    {
        // Arrange
        var utcNow = DateTime.UtcNow.Floor(TimeSpan.FromMilliseconds(1));
        var stacks = Enumerable.Range(0, 25).Select(_ => _stackData.GenerateStack(generateId: true, projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, utcFirstOccurrence: utcNow.AddDays(-1), utcLastOccurrence: utcNow.AddDays(-1), totalOccurrences: 1)).ToList();
        await _stackRepository.AddAsync(stacks);
        for (int i = 0; i < stacks.Count; i++)
            await _stackService.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, stacks[i].Id, utcNow.AddMinutes(-i), utcNow.AddMinutes(i), i + 1);

        string deletedStackId = ObjectId.GenerateNewId().ToString();
        await _stackService.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, deletedStackId, utcNow, utcNow, 5);

        // Act
        await _stackService.SaveStackUsagesAsync(false, TestCancellationToken);
        await _stackService.SaveStackUsagesAsync(false, TestCancellationToken);

        // Assert
        var savedStacks = await _stackRepository.GetByIdsAsync(stacks.Select(s => s.Id).ToArray());
        Assert.Equal(
            stacks.Select((s, i) => (s.Id, i + 2, utcNow.AddDays(-1), utcNow.AddMinutes(i))),
            savedStacks.OrderBy(s => stacks.FindIndex(stack => String.Equals(stack.Id, s.Id, StringComparison.Ordinal))).Select(s => (s.Id, s.TotalOccurrences, s.FirstOccurrence, s.LastOccurrence)));

        var pendingStacks = await _cache.GetListAsync<StackUsageKey>(StackService.GetStackOccurrenceSetCacheKey());
        Assert.True(!pendingStacks.HasValue || pendingStacks.Value.Count is 0);
        foreach (string stackId in stacks.Select(s => s.Id).Append(deletedStackId))
            Assert.Equal(0, await _cache.GetAsync<long>(StackService.GetStackOccurrenceCountCacheKey(stackId), 0));
    }

    [Fact]
    public async Task SaveStackUsagesAsync_SomeStacksFail_KeepsTheirPendingCounts()
    {
        // Arrange
        var utcNow = DateTime.UtcNow.Floor(TimeSpan.FromMilliseconds(1));
        var stacks = Enumerable.Range(0, 8).Select(_ => _stackData.GenerateStack(generateId: true, projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId)).ToList();
        await _stackRepository.AddAsync(stacks);
        foreach (var stack in stacks)
            await _stackService.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, stack.Id, utcNow, utcNow, 3);

        var cache = DispatchProxy.Create<ICacheClient, FailingProxy>();
        ((FailingProxy)(object)cache).Configure(_cache, args => args is [string key, ..] && String.Equals(key, StackService.GetStackOccurrenceCountCacheKey(stacks[2].Id), StringComparison.Ordinal));
        var repository = DispatchProxy.Create<IStackRepository, FailingProxy>();
        ((FailingProxy)(object)repository).Configure(_stackRepository, args => args is [_, _, string stackId, ..] && String.Equals(stackId, stacks[5].Id, StringComparison.Ordinal));
        var failingService = new StackService(repository, cache, TimeProvider, Log);

        // Act
        await failingService.SaveStackUsagesAsync(false, TestCancellationToken);
        var stacksAfterFailure = await _stackRepository.GetByIdsAsync(stacks.Select(s => s.Id).ToArray());
        await _stackService.SaveStackUsagesAsync(false, TestCancellationToken);

        // Assert
        Assert.Equal(new[] { stacks[2].Id, stacks[5].Id }.Order(StringComparer.Ordinal), stacksAfterFailure.Where(s => s.TotalOccurrences is 0).Select(s => s.Id).Order(StringComparer.Ordinal));
        var savedStacks = await _stackRepository.GetByIdsAsync(stacks.Select(s => s.Id).ToArray());
        Assert.Equal(8, savedStacks.Count);
        Assert.All(savedStacks, s => Assert.Equal(3, s.TotalOccurrences));
    }

    [Fact]
    public async Task SaveStackUsagesAsync_CountCannotBeTaken_KeepsPendingCountAndDates()
    {
        // Arrange
        var utcNow = DateTime.UtcNow.Floor(TimeSpan.FromMilliseconds(1));
        var stack = await _stackRepository.AddAsync(_stackData.GenerateStack(generateId: true, projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId));
        await _stackService.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, stack.Id, utcNow.AddMinutes(-2), utcNow.AddMinutes(-1), 3);
        var cache = DispatchProxy.Create<ICacheClient, FailingProxy>();
        ((FailingProxy)(object)cache).Configure(_cache, args => args is [string, long and < 0, ..]);
        var failingService = new StackService(_stackRepository, cache, TimeProvider, Log);

        // Act
        await failingService.SaveStackUsagesAsync(false, TestCancellationToken);

        // Assert
        Assert.Equal(3, await _cache.GetAsync<long>(StackService.GetStackOccurrenceCountCacheKey(stack.Id), 0));
        Assert.Equal(utcNow.AddMinutes(-2), await _cache.GetUnixTimeMillisecondsAsync(StackService.GetStackOccurrenceMinDateCacheKey(stack.Id)));
        Assert.Equal(utcNow.AddMinutes(-1), await _cache.GetUnixTimeMillisecondsAsync(StackService.GetStackOccurrenceMaxDateCacheKey(stack.Id)));
        var pendingStacks = await _cache.GetListAsync<StackUsageKey>(StackService.GetStackOccurrenceSetCacheKey());
        Assert.Equal(stack.Id, Assert.Single(pendingStacks.Value!).StackId);
        Assert.Equal(0, (await _stackRepository.GetByIdAsync(stack.Id))!.TotalOccurrences);
    }

    private class FailingProxy : DispatchProxy
    {
        private object _inner = null!;
        private Func<object?[], bool> _shouldFail = null!;

        public void Configure(object inner, Func<object?[], bool> shouldFail)
        {
            _inner = inner;
            _shouldFail = shouldFail;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (_shouldFail(args ?? []))
                throw new InvalidOperationException("Not available");

            return targetMethod!.Invoke(_inner, args);
        }
    }

    [Fact]
    public async Task SaveStackUsagesAsync_AlreadyCancelled_KeepsPendingCounts()
    {
        // Arrange
        var stack = await _stackRepository.AddAsync(_stackData.GenerateStack(id: TestConstants.StackId, projectId: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId));
        await _stackService.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, stack.Id, DateTime.UtcNow, DateTime.UtcNow, 10);
        using var cancellationTokenSource = new CancellationTokenSource();
        await cancellationTokenSource.CancelAsync();

        // Act
        await _stackService.SaveStackUsagesAsync(false, cancellationTokenSource.Token);

        // Assert
        Assert.Equal(10, await _cache.GetAsync<long>(StackService.GetStackOccurrenceCountCacheKey(stack.Id), 0));
        Assert.Equal(0, (await _stackRepository.GetByIdAsync(stack.Id))!.TotalOccurrences);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SaveStackUsagesAsync_StackCannotBeSaved_KeepsPendingCount(bool throws)
    {
        // Arrange
        var utcNow = DateTime.UtcNow.Floor(TimeSpan.FromMilliseconds(1));
        await _stackService.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId, utcNow.AddMinutes(-1), utcNow, 3);

        var repository = new Mock<IStackRepository>();
        var increment = repository.Setup(r => r.IncrementEventCounterAsync(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId, It.IsAny<DateTime>(), It.IsAny<DateTime>(), 3, false));
        if (throws)
            increment.ThrowsAsync(new InvalidOperationException("Not available"));
        else
            increment.ReturnsAsync(false);

        var failingService = new StackService(repository.Object, _cache, TimeProvider, Log);

        // Act
        await failingService.SaveStackUsagesAsync(false, TestCancellationToken);

        // Assert
        repository.VerifyAll();
        Assert.Equal(3, await _cache.GetAsync<long>(StackService.GetStackOccurrenceCountCacheKey(TestConstants.StackId), 0));
        Assert.Equal(utcNow.AddMinutes(-1), await _cache.GetUnixTimeMillisecondsAsync(StackService.GetStackOccurrenceMinDateCacheKey(TestConstants.StackId)));
        Assert.Equal(utcNow, await _cache.GetUnixTimeMillisecondsAsync(StackService.GetStackOccurrenceMaxDateCacheKey(TestConstants.StackId)));
        var pendingStacks = await _cache.GetListAsync<StackUsageKey>(StackService.GetStackOccurrenceSetCacheKey());
        Assert.Equal(TestConstants.StackId, Assert.Single(pendingStacks.Value!).StackId);
    }

    [Fact]
    public async Task SaveStackUsagesAsync_CountIsMissing_RemovesDatesWithoutSaving()
    {
        // Arrange
        await _stackService.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId, DateTime.UtcNow, DateTime.UtcNow, 3);
        await _cache.RemoveAsync(StackService.GetStackOccurrenceCountCacheKey(TestConstants.StackId));
        var repository = new Mock<IStackRepository>(MockBehavior.Strict);
        var service = new StackService(repository.Object, _cache, TimeProvider, Log);

        // Act
        await service.SaveStackUsagesAsync(false, TestCancellationToken);

        // Assert
        repository.VerifyNoOtherCalls();
        Assert.False(await _cache.ExistsAsync(StackService.GetStackOccurrenceMinDateCacheKey(TestConstants.StackId)));
        Assert.False(await _cache.ExistsAsync(StackService.GetStackOccurrenceMaxDateCacheKey(TestConstants.StackId)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task IncrementStackUsageAsync_NoOccurrences_DoesNotAddStack(int count)
    {
        // Act
        await _stackService.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId, DateTime.UtcNow, DateTime.UtcNow, count);

        // Assert
        Assert.False(await _cache.ExistsAsync(StackService.GetStackOccurrenceSetCacheKey()));
        Assert.False(await _cache.ExistsAsync(StackService.GetStackOccurrenceCountCacheKey(TestConstants.StackId)));
    }
}
