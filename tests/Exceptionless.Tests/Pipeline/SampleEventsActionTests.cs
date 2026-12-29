using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Services;
using Xunit;

namespace Exceptionless.Tests.Pipeline;

public sealed class SampleEventsActionTests : TestWithServices
{
    private readonly SampleEventsAction _action;
    private readonly Organization _organization = new() { Id = "664ec4c1f12e4f2b7a0d3200", Name = "Test", MaxEventsPerMonth = 15_000 };
    private readonly Project _project = new() { Id = "664ec4c1f12e4f2b7a0d3201", Name = "Test", EventSamplingEnabled = true };

    public SampleEventsActionTests(ITestOutputHelper output) : base(output)
    {
        TimeProvider.SetUtcNow(new DateTime(2015, 2, 13, 0, 0, 0, DateTimeKind.Utc));
        _action = GetService<SampleEventsAction>();
    }

    [Fact]
    public async Task ProcessBatchAsync_HalfOfWindowUsed_StoresOneInTwentyEvents()
    {
        // Arrange
        _organization.MaxEventsPerMonth = 1_000_000;
        int half = GetWindowEventLimit() / 2;
        var posts = Enumerable.Range(0, half / 50 + 40).Select(_ => CreateContexts(50)).ToList();

        // Act
        foreach (var post in posts)
            await _action.ProcessBatchAsync(post);

        // Assert
        var contexts = posts.SelectMany(post => post).ToList();
        Assert.DoesNotContain(contexts.Take(half), c => c.IsBlocked);

        // 100 are expected. Less than one in a billion runs falls outside this range.
        Assert.InRange(contexts.Skip(half).Count(c => !c.IsBlocked), 40, 170);
    }

    [Fact]
    public async Task ProcessBatchAsync_SpikeLargerThanWindow_LeavesLastQuarterUntilNextWindow()
    {
        // Arrange
        int windowEventLimit = GetWindowEventLimit();
        var spike = CreateContexts(5000);
        var sameWindow = CreateContexts(500);
        var nextWindow = CreateContexts(windowEventLimit / 2);

        // Act
        await _action.ProcessBatchAsync(spike);
        await _action.ProcessBatchAsync(sameWindow);
        TimeProvider.Advance(TimeSpan.FromMinutes(5));
        await _action.ProcessBatchAsync(nextWindow);

        // Assert
        Assert.Equal(windowEventLimit * 3 / 4, spike.Count(c => !c.IsCancelled));
        Assert.All(sameWindow, c => Assert.True(c.IsCancelled));
        Assert.DoesNotContain(nextWindow, c => c.IsCancelled);
    }

    [Fact]
    public async Task ProcessBatchAsync_WindowUsedUp_StoresOnlyImportantEvents()
    {
        // Arrange
        await _action.ProcessBatchAsync(CreateContexts(5000));
        var contexts = CreateContexts(6);
        contexts[0].IsNew = true;
        contexts[1].IsRegression = true;
        contexts[2].Event.MarkAsCritical();
        contexts[3].Event.Type = Event.KnownTypes.Session;
        contexts[4].Event.Type = Event.KnownTypes.SessionEnd;

        // Act
        await _action.ProcessBatchAsync(contexts);

        // Assert
        Assert.Equal([false, false, false, false, false, true], contexts.Select(c => c.IsBlocked));
    }

    [Fact]
    public async Task ProcessBatchAsync_NotificationPending_StoresOneEventPerStack()
    {
        // Arrange
        _organization.HasPremiumFeatures = true;
        await _action.ProcessBatchAsync(CreateContexts(5000));
        var contexts = CreateContexts(100);
        Stack[] stacks = [new() { Id = "664ec4c1f12e4f2b7a0d3301", IsNewNotificationPending = true }, new() { Id = "664ec4c1f12e4f2b7a0d3302", IsNewNotificationPending = true }];
        for (int i = 0; i < contexts.Count; i++)
        {
            contexts[i].Stack = stacks[i % 2];
            contexts[i].Event.StackId = stacks[i % 2].Id;
        }

        // Act
        await _action.ProcessBatchAsync(contexts);

        // Assert
        Assert.Equal(contexts.Take(2), contexts.Where(c => !c.IsBlocked));
    }

    [Theory]
    [InlineData(false, 15_000, 13, false)]
    [InlineData(true, 15_000, 13, true)]
    [InlineData(true, 15_000, 28, false)]
    [InlineData(true, 400, 13, false)]
    [InlineData(true, -1, 13, false)]
    public async Task ProcessBatchAsync_SamplingOffOrRetryOrNotThrottled_StoresEveryEvent(bool isEnabled, int maxEventsPerMonth, int day, bool isRetry)
    {
        // Arrange
        TimeProvider.SetUtcNow(new DateTime(2015, 2, day, 0, 0, 0, DateTimeKind.Utc));
        _organization.MaxEventsPerMonth = maxEventsPerMonth;
        _project.EventSamplingEnabled = isEnabled;
        var contexts = CreateContexts(500, isRetry);

        // Act
        await _action.ProcessBatchAsync(contexts);

        // Assert
        Assert.DoesNotContain(contexts, c => c.IsBlocked);
    }

    private int GetWindowEventLimit()
    {
        var usageService = GetService<UsageService>();
        var bucket = usageService.GetThrottledBucket(_organization);
        Assert.NotNull(bucket);
        return bucket.Value.EventLimit;
    }

    private List<EventContext> CreateContexts(int count, bool isRetry = false)
    {
        var post = new EventPost(false) { SkipSampling = isRetry };
        return Enumerable.Range(0, count).Select(_ => new EventContext(new PersistentEvent { Type = Event.KnownTypes.Log }, _organization, _project, post)).ToList();
    }
}
