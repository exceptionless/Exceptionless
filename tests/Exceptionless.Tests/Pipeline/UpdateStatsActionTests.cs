using System.Reflection;
using Exceptionless.Core;
using Exceptionless.Core.Models;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Exceptionless.Tests.Services;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Repositories.Utility;
using Moq;
using Xunit;

namespace Exceptionless.Tests.Pipeline;

public sealed class UpdateStatsActionTests : TestWithServices
{
    private readonly UpdateStatsAction _action;
    private readonly ICacheClient _cache;
    private readonly Organization _organization;
    private readonly Project _project;

    public UpdateStatsActionTests(ITestOutputHelper output) : base(output)
    {
        _action = GetService<UpdateStatsAction>();
        _cache = GetService<ICacheClient>();
        var organizationData = GetService<OrganizationData>();
        var projectData = GetService<ProjectData>();
        var billingManager = GetService<Core.Billing.BillingManager>();
        var plans = GetService<Core.Billing.BillingPlans>();
        _organization = organizationData.GenerateSampleOrganization(billingManager, plans);
        _project = projectData.GenerateSampleProject();
    }

    [Fact]
    public async Task ProcessBatchAsync_EventsForManyStacks_CountsEachStackAndIsolatesFailures()
    {
        // Arrange
        var startUtc = new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
        var firstStack = new Stack { Id = ObjectId.GenerateNewId().ToString(), FirstOccurrence = startUtc.UtcDateTime, LastOccurrence = startUtc.UtcDateTime, TotalOccurrences = 5 };
        var secondStack = new Stack { Id = ObjectId.GenerateNewId().ToString(), FirstOccurrence = startUtc.UtcDateTime, LastOccurrence = startUtc.UtcDateTime, TotalOccurrences = 1 };
        var newStack = new Stack { Id = ObjectId.GenerateNewId().ToString(), FirstOccurrence = startUtc.UtcDateTime, LastOccurrence = startUtc.UtcDateTime, TotalOccurrences = 1 };
        var invalidStack = new Stack { Id = String.Empty };
        var unloadedContext = CreateContext(new Stack { Id = ObjectId.GenerateNewId().ToString() }, startUtc);
        unloadedContext.Stack = null;
        var contexts = new List<EventContext>
        {
            CreateContext(firstStack, startUtc.AddMinutes(-2)),
            CreateContext(secondStack, startUtc.AddMinutes(1)),
            CreateContext(invalidStack, startUtc),
            CreateContext(firstStack, startUtc.AddMinutes(3)),
            CreateContext(newStack, startUtc, isNew: true),
            unloadedContext
        };

        // Act
        await _action.ProcessBatchAsync(contexts);

        // Assert
        Assert.Equal([false, false, true, false, false, false], contexts.Select(c => c.HasError));
        Assert.Equal((7, startUtc.AddMinutes(-2).UtcDateTime, startUtc.AddMinutes(3).UtcDateTime), (firstStack.TotalOccurrences, firstStack.FirstOccurrence, firstStack.LastOccurrence));
        Assert.Equal((2, startUtc.UtcDateTime, startUtc.AddMinutes(1).UtcDateTime), (secondStack.TotalOccurrences, secondStack.FirstOccurrence, secondStack.LastOccurrence));
        Assert.Equal(1, newStack.TotalOccurrences);

        Assert.Equal((2, startUtc.AddMinutes(-2).UtcDateTime, startUtc.AddMinutes(3).UtcDateTime), await GetPendingUsageAsync(firstStack.Id));
        Assert.Equal((1, startUtc.AddMinutes(1).UtcDateTime, startUtc.AddMinutes(1).UtcDateTime), await GetPendingUsageAsync(secondStack.Id));
        var pendingStacks = await _cache.GetListAsync<StackUsageKey>(StackService.GetStackOccurrenceSetCacheKey());
        Assert.Equal([firstStack.Id, secondStack.Id, unloadedContext.Event.StackId], pendingStacks.Value!.Select(s => s.StackId).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ProcessBatchAsync_OnlyNewStacks_DoesNotCallCache()
    {
        // Arrange
        var cache = Assert.IsType<InMemoryCacheClient>(_cache);
        var stack = new Stack { Id = ObjectId.GenerateNewId().ToString(), TotalOccurrences = 1 };
        long calls = cache.Calls;

        // Act
        await _action.ProcessBatchAsync([CreateContext(stack, new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero), isNew: true)]);

        // Assert
        Assert.Equal(calls, cache.Calls);
    }

    [Fact]
    public async Task ProcessBatchAsync_StacksCannotBeListedForSave_FailsTheirEvents()
    {
        // Arrange
        var startUtc = new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
        var stack = new Stack { Id = ObjectId.GenerateNewId().ToString(), TotalOccurrences = 5 };
        var newStack = new Stack { Id = ObjectId.GenerateNewId().ToString(), TotalOccurrences = 1 };
        var contexts = new List<EventContext> { CreateContext(stack, startUtc), CreateContext(newStack, startUtc, isNew: true) };
        await _cache.SetAsync(StackService.GetStackOccurrenceSetCacheKey(), "not a list");

        // Act
        await _action.ProcessBatchAsync(contexts);

        // Assert
        Assert.Equal([true, false], contexts.Select(c => c.HasError));
        Assert.Equal(5, stack.TotalOccurrences);
    }

    [Fact]
    public async Task ProcessBatchAsync_UpdatingDatesOfNewStackFails_DoesNotFailTheEvent()
    {
        // Arrange
        var startUtc = new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
        var stack = new Stack { Id = ObjectId.GenerateNewId().ToString(), FirstOccurrence = startUtc.UtcDateTime, LastOccurrence = startUtc.UtcDateTime, TotalOccurrences = 1 };
        // Another event took over as the first occurrence, so the dates of the stack are not the dates of this event.
        var context = CreateContext(stack, startUtc.AddMinutes(1), isNew: true);
        var stackRepository = new Mock<IStackRepository>();
        stackRepository.Setup(r => r.UpdateFirstOccurrenceDateAsync(stack, startUtc.AddMinutes(1).UtcDateTime)).ThrowsAsync(new InvalidOperationException("Not available"));
        var stackService = GetService<StackService>();
        var options = GetService<AppOptions>();
        var action = new UpdateStatsAction(stackService, stackRepository.Object, options, Log);

        // Act
        await action.ProcessBatchAsync([context]);

        // Assert
        stackRepository.VerifyAll();
        // A failed event is not reported as new.
        Assert.False(context.HasError);
        Assert.Equal(1, stack.TotalOccurrences);
    }

    [Fact]
    public async Task ProcessBatchAsync_ErrorHandlerFails_StillFailsTheirEvents()
    {
        // Arrange
        var stack = new Stack { Id = String.Empty, TotalOccurrences = 5 };
        var logger = new Mock<ILogger>();
        logger.Setup(l => l.BeginScope(It.IsAny<Dictionary<string, object>>())).Throws(new InvalidOperationException("Not available"));
        var loggerFactory = new Mock<ILoggerFactory>();
        loggerFactory.Setup(f => f.CreateLogger(It.IsAny<string>())).Returns(logger.Object);
        var stackService = GetService<StackService>();
        var options = GetService<AppOptions>();
        var stackRepository = GetService<IStackRepository>();
        var action = new UpdateStatsAction(stackService, stackRepository, options, loggerFactory.Object);
        var context = CreateContext(stack, new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero));

        // Act
        await action.ProcessBatchAsync([context]);

        // Assert
        logger.VerifyAll();
        Assert.IsType<ArgumentException>(context.Exception);
        Assert.Equal(5, stack.TotalOccurrences);
    }

    [Fact]
    public async Task ProcessBatchAsync_SaveRunsBeforeEventIsCounted_NextSaveCountsEvent()
    {
        // Arrange
        var startUtc = new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
        var stack = new Stack { Id = ObjectId.GenerateNewId().ToString(), TotalOccurrences = 5 };
        var stackRepository = new Mock<IStackRepository>();
        stackRepository.Setup(r => r.IncrementEventCounterAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<int>(), It.IsAny<bool>())).ReturnsAsync(true);
        var saver = new StackService(stackRepository.Object, _cache, TimeProvider, Log);
        var cache = DispatchProxy.Create<ICacheClient, StackServiceCacheTests.BeforeCallProxy>();
        ((StackServiceCacheTests.BeforeCallProxy)(object)cache).Configure(_cache, nameof(ICacheClient.IncrementAsync), () => saver.SaveStackUsagesAsync(cancellationToken: TestCancellationToken));
        var options = GetService<AppOptions>();
        var action = new UpdateStatsAction(new StackService(stackRepository.Object, cache, TimeProvider, Log), options, Log);
        await action.ProcessBatchAsync([CreateContext(stack, startUtc)]);

        // Act
        await saver.SaveStackUsagesAsync(cancellationToken: TestCancellationToken);

        // Assert
        stackRepository.Verify(r => r.IncrementEventCounterAsync(_organization.Id, _project.Id, stack.Id, startUtc.UtcDateTime, startUtc.UtcDateTime, 1, true), Times.Once);
    }

    [Fact]
    public async Task ProcessBatchAsync_DateCannotBeWritten_NextSaveCountsEvent()
    {
        // Arrange
        var startUtc = new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
        var stack = new Stack { Id = ObjectId.GenerateNewId().ToString(), TotalOccurrences = 5 };
        var stackRepository = new Mock<IStackRepository>();
        stackRepository.Setup(r => r.IncrementEventCounterAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<int>(), It.IsAny<bool>())).ReturnsAsync(true);
        var cache = DispatchProxy.Create<ICacheClient, StackServiceCacheTests.BeforeCallProxy>();
        ((StackServiceCacheTests.BeforeCallProxy)(object)cache).Configure(_cache, nameof(ICacheClient.SetIfLowerAsync), () => throw new InvalidOperationException("Not available"));
        var options = GetService<AppOptions>();
        var stackService = new StackService(stackRepository.Object, cache, TimeProvider, Log);
        var action = new UpdateStatsAction(stackService, options, Log);
        await action.ProcessBatchAsync([CreateContext(stack, startUtc)]);

        // Act
        await stackService.SaveStackUsagesAsync(cancellationToken: TestCancellationToken);

        // Assert
        stackRepository.Verify(r => r.IncrementEventCounterAsync(_organization.Id, _project.Id, stack.Id, It.IsAny<DateTime>(), startUtc.UtcDateTime, 1, true), Times.Once);
    }

    private EventContext CreateContext(Stack stack, DateTimeOffset date, bool isNew = false)
    {
        return new EventContext(new PersistentEvent { StackId = stack.Id, Date = date }, _organization, _project) { Stack = stack, IsNew = isNew };
    }

    private async Task<(long Count, DateTime FirstUtc, DateTime LastUtc)> GetPendingUsageAsync(string stackId)
    {
        return (
            await _cache.GetAsync<long>(StackService.GetStackOccurrenceCountCacheKey(stackId), 0),
            await _cache.GetUnixTimeMillisecondsAsync(StackService.GetStackOccurrenceMinDateCacheKey(stackId)),
            await _cache.GetUnixTimeMillisecondsAsync(StackService.GetStackOccurrenceMaxDateCacheKey(stackId))
        );
    }
}
