using Exceptionless.Core.Models;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Services;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Repositories.Utility;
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
        _organization = GetService<OrganizationData>().GenerateSampleOrganization(GetService<Core.Billing.BillingManager>(), GetService<Core.Billing.BillingPlans>());
        _project = GetService<ProjectData>().GenerateSampleProject();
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
        var contexts = new List<EventContext>
        {
            CreateContext(firstStack, startUtc.AddMinutes(-2)),
            CreateContext(secondStack, startUtc.AddMinutes(1)),
            CreateContext(invalidStack, startUtc),
            CreateContext(firstStack, startUtc.AddMinutes(3)),
            CreateContext(newStack, startUtc, isNew: true)
        };

        // Act
        await _action.ProcessBatchAsync(contexts);

        // Assert
        Assert.Equal([false, false, true, false, false], contexts.Select(c => c.HasError));
        Assert.Equal((7, startUtc.AddMinutes(-2).UtcDateTime, startUtc.AddMinutes(3).UtcDateTime), (firstStack.TotalOccurrences, firstStack.FirstOccurrence, firstStack.LastOccurrence));
        Assert.Equal((2, startUtc.UtcDateTime, startUtc.AddMinutes(1).UtcDateTime), (secondStack.TotalOccurrences, secondStack.FirstOccurrence, secondStack.LastOccurrence));
        Assert.Equal(1, newStack.TotalOccurrences);

        Assert.Equal((2, startUtc.AddMinutes(-2).UtcDateTime, startUtc.AddMinutes(3).UtcDateTime), await GetPendingUsageAsync(firstStack.Id));
        Assert.Equal((1, startUtc.AddMinutes(1).UtcDateTime, startUtc.AddMinutes(1).UtcDateTime), await GetPendingUsageAsync(secondStack.Id));
        var pendingStacks = await _cache.GetListAsync<StackUsageKey>(StackService.GetStackOccurrenceSetCacheKey());
        Assert.Equal([firstStack.Id, secondStack.Id], pendingStacks.Value!.Select(s => s.StackId).Order(StringComparer.Ordinal));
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
