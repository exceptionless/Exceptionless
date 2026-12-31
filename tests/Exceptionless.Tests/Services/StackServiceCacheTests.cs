using System.Reflection;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Moq;
using Xunit;

namespace Exceptionless.Tests.Services;

public sealed class StackServiceCacheTests : TestWithServices
{
    private readonly ICacheClient _cache;
    private readonly StackService _stackService;

    public StackServiceCacheTests(ITestOutputHelper output) : base(output)
    {
        _cache = GetService<ICacheClient>();
        _stackService = GetService<StackService>();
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
        // Arrange
        var utcNow = DateTime.UtcNow;

        // Act
        await _stackService.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId, utcNow, utcNow, count);

        // Assert
        Assert.False(await _cache.ExistsAsync(StackService.GetStackOccurrenceSetCacheKey()));
        Assert.False(await _cache.ExistsAsync(StackService.GetStackOccurrenceCountCacheKey(TestConstants.StackId)));
    }

    [Fact]
    public async Task IncrementStackUsageAsync_SaveRunsBeforeCountIsWritten_NextSaveCountsEvent()
    {
        // Arrange
        var utcNow = DateTime.UtcNow;
        var repository = new Mock<IStackRepository>();
        repository.Setup(r => r.IncrementEventCounterAsync(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId, It.IsAny<DateTime>(), It.IsAny<DateTime>(), 1, false)).ReturnsAsync(true);
        var saver = new StackService(repository.Object, _cache, TimeProvider, Log);
        var cache = CreateForwardingCache();
        cache.Setup(c => c.IncrementAsync(It.IsAny<string>(), It.IsAny<long>(), It.IsAny<TimeSpan?>()))
            .Returns(async (string key, long amount, TimeSpan? expiresIn) =>
            {
                await saver.SaveStackUsagesAsync(false, TestCancellationToken);
                return await _cache.IncrementAsync(key, amount, expiresIn);
            });
        var service = new StackService(repository.Object, cache.Object, TimeProvider, Log);

        // Act
        await service.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId, utcNow, utcNow, 1);
        await saver.SaveStackUsagesAsync(false, TestCancellationToken);

        // Assert
        repository.Verify(r => r.IncrementEventCounterAsync(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId, It.IsAny<DateTime>(), It.IsAny<DateTime>(), 1, false), Times.Once);
    }

    [Fact]
    public async Task IncrementStackUsageAsync_DateCannotBeWritten_StillListsStack()
    {
        // Arrange
        var utcNow = DateTime.UtcNow;
        var cache = CreateForwardingCache();
        cache.Setup(c => c.SetIfLowerAsync(It.IsAny<string>(), It.IsAny<long>(), It.IsAny<TimeSpan?>())).ThrowsAsync(new InvalidOperationException("Not available"));
        var repository = new Mock<IStackRepository>();
        var service = new StackService(repository.Object, cache.Object, TimeProvider, Log);

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId, utcNow, utcNow, 1));

        // Assert
        Assert.Equal(1, await _cache.GetAsync<long>(StackService.GetStackOccurrenceCountCacheKey(TestConstants.StackId), 0));
        var pendingStacks = await _cache.GetListAsync<StackUsageKey>(StackService.GetStackOccurrenceSetCacheKey());
        Assert.Equal(TestConstants.StackId, Assert.Single(pendingStacks.Value!).StackId);
    }

    [Theory]
    [InlineData(-90, true)] // Older than the pending events.
    [InlineData(-90, false)]
    [InlineData(-30, true)] // Between the pending events, so it changes neither of their dates.
    [InlineData(-30, false)]
    public async Task SaveStackUsagesAsync_EventArrivesDuringSave_NextSaveUsesItsDate(int minutes, bool beforeCountIsTaken)
    {
        // Arrange
        var utcNow = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        TimeProvider.SetUtcNow(utcNow);
        var (firstUtc, lastUtc, lateUtc) = (utcNow.AddMinutes(-60), utcNow.AddMinutes(-10), utcNow.AddMinutes(minutes));
        await _stackService.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId, firstUtc, lastUtc, 3);

        var saves = new List<(DateTime FirstUtc, DateTime LastUtc, int Count)>();
        var repository = new Mock<IStackRepository>();
        repository.Setup(r => r.IncrementEventCounterAsync(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<int>(), false))
            .Callback((string _, string _, string _, DateTime minUtc, DateTime maxUtc, int count, bool _) => saves.Add((minUtc, maxUtc, count))).ReturnsAsync(true);

        var cache = DispatchProxy.Create<ICacheClient, EventDuringSaveProxy>();
        ((EventDuringSaveProxy)(object)cache).Configure(_cache, beforeCountIsTaken, () => _stackService.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId, lateUtc, lateUtc, 1));
        var service = new StackService(repository.Object, cache, TimeProvider, Log);

        // Act
        await service.SaveStackUsagesAsync(false, TestCancellationToken);
        await service.SaveStackUsagesAsync(false, TestCancellationToken);

        // Assert
        Assert.Equal([3, 1], saves.Select(s => s.Count));
        Assert.Equal((firstUtc, lastUtc), (saves[0].FirstUtc, saves[0].LastUtc));
        Assert.InRange(saves[1].FirstUtc, lateUtc < firstUtc ? lateUtc : firstUtc, lateUtc);
        Assert.InRange(saves[1].LastUtc, lateUtc, lastUtc);
    }

    [Fact]
    public async Task SaveStackUsagesAsync_EventArrivesWhileStackIsTakenOffList_CountsEvent()
    {
        // Arrange
        var utcNow = DateTime.UtcNow;
        await _stackService.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId, utcNow, utcNow, 3);
        int savedCount = 0;
        var repository = new Mock<IStackRepository>();
        repository.Setup(r => r.IncrementEventCounterAsync(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<int>(), false))
            .Callback((string _, string _, string _, DateTime _, DateTime _, int count, bool _) => savedCount += count).ReturnsAsync(true);
        var cache = DispatchProxy.Create<ICacheClient, HeldListRemoveProxy>();
        var heldCache = (HeldListRemoveProxy)(object)cache;
        heldCache.Inner = _cache;
        var service = new StackService(repository.Object, cache, TimeProvider, Log);

        // Act
        var save = service.SaveStackUsagesAsync(false, TestCancellationToken);
        await _stackService.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId, utcNow, utcNow, 1);
        heldCache.Release.SetResult();
        await save;
        await service.SaveStackUsagesAsync(false, TestCancellationToken);

        // Assert
        Assert.Equal(4, savedCount);
    }

    /// <summary>
    /// Writes counts and the list of pending stacks to the real cache, so that a test can change one of the calls.
    /// </summary>
    private Mock<ICacheClient> CreateForwardingCache()
    {
        var cache = new Mock<ICacheClient>();
        cache.Setup(c => c.IncrementAsync(It.IsAny<string>(), It.IsAny<long>(), It.IsAny<TimeSpan?>()))
            .Returns((string key, long amount, TimeSpan? expiresIn) => _cache.IncrementAsync(key, amount, expiresIn));
        cache.Setup(c => c.ListAddAsync(It.IsAny<string>(), It.IsAny<IEnumerable<StackUsageKey>>(), It.IsAny<TimeSpan?>()))
            .Returns((string key, IEnumerable<StackUsageKey> values, TimeSpan? expiresIn) => _cache.ListAddAsync(key, values, expiresIn));

        return cache;
    }

    /// <summary>
    /// Takes stacks off the list only after the test releases it.
    /// </summary>
    private class HeldListRemoveProxy : DispatchProxy
    {
        public ICacheClient Inner { get; set; } = null!;
        public TaskCompletionSource Release { get; } = new();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (String.Equals(targetMethod!.Name, nameof(ICacheClient.ListRemoveAsync), StringComparison.Ordinal))
                return RemoveAsync(() => (Task<long>)targetMethod.Invoke(Inner, args)!);

            return targetMethod.Invoke(Inner, args);
        }

        private async Task<long> RemoveAsync(Func<Task<long>> remove)
        {
            await Release.Task;
            return await remove();
        }
    }

    /// <summary>
    /// Counts another event once, right before or after the save takes the pending count.
    /// </summary>
    private class EventDuringSaveProxy : DispatchProxy
    {
        private ICacheClient _inner = null!;
        private bool _beforeCountIsTaken;
        private Func<Task>? _addEvent;

        public void Configure(ICacheClient inner, bool beforeCountIsTaken, Func<Task> addEvent)
        {
            _inner = inner;
            _beforeCountIsTaken = beforeCountIsTaken;
            _addEvent = addEvent;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (args is [string, long and < 0, ..] && _addEvent is { } addEvent)
            {
                _addEvent = null;
                return TakeCountAsync(addEvent, () => (Task<long>)targetMethod!.Invoke(_inner, args)!);
            }

            return targetMethod!.Invoke(_inner, args);
        }

        private async Task<long> TakeCountAsync(Func<Task> addEvent, Func<Task<long>> takeCount)
        {
            if (_beforeCountIsTaken)
                await addEvent();

            long count = await takeCount();
            if (!_beforeCountIsTaken)
                await addEvent();

            return count;
        }
    }
}
