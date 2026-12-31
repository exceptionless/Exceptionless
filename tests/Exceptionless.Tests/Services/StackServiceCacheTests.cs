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
        var cache = DispatchProxy.Create<ICacheClient, BeforeCallProxy>();
        ((BeforeCallProxy)(object)cache).Configure(_cache, nameof(ICacheClient.IncrementAsync), () => saver.SaveStackUsagesAsync(false, TestCancellationToken));
        var service = new StackService(repository.Object, cache, TimeProvider, Log);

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
        var repository = new Mock<IStackRepository>();
        var cache = DispatchProxy.Create<ICacheClient, BeforeCallProxy>();
        ((BeforeCallProxy)(object)cache).Configure(_cache, nameof(ICacheClient.SetIfLowerAsync), () => throw new InvalidOperationException("Not available"));
        var service = new StackService(repository.Object, cache, TimeProvider, Log);

        // Act
        var exception = await Record.ExceptionAsync(() => service.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId, utcNow, utcNow, 1));

        // Assert
        Assert.IsType<InvalidOperationException>(exception);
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
        var release = new TaskCompletionSource();
        var cache = DispatchProxy.Create<ICacheClient, BeforeCallProxy>();
        ((BeforeCallProxy)(object)cache).Configure(_cache, nameof(ICacheClient.ListRemoveAsync), () => release.Task);
        var service = new StackService(repository.Object, cache, TimeProvider, Log);

        // Act
        var save = service.SaveStackUsagesAsync(false, TestCancellationToken);
        await _stackService.IncrementStackUsageAsync(TestConstants.OrganizationId, TestConstants.ProjectId, TestConstants.StackId, utcNow, utcNow, 1);
        release.SetResult();
        await save;
        await service.SaveStackUsagesAsync(false, TestCancellationToken);

        // Assert
        Assert.Equal(4, savedCount);
    }

    /// <summary>
    /// Runs a task before every call of one method.
    /// </summary>
    internal class BeforeCallProxy : DispatchProxy
    {
        private ICacheClient _inner = null!;
        private string _methodName = null!;
        private Func<Task> _beforeCall = null!;

        public void Configure(ICacheClient inner, string methodName, Func<Task> beforeCall)
        {
            _inner = inner;
            _methodName = methodName;
            _beforeCall = beforeCall;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (String.Equals(targetMethod!.Name, _methodName, StringComparison.Ordinal))
                return CallAsync(() => (Task<long>)targetMethod.Invoke(_inner, args)!);

            return targetMethod.Invoke(_inner, args);
        }

        private async Task<long> CallAsync(Func<Task<long>> call)
        {
            await _beforeCall();
            return await call();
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
