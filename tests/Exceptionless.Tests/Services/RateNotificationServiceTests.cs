using Exceptionless.Core.Models;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.Core.Services;
using Exceptionless.Tests.Utility;
using Foundatio.Jobs;
using Foundatio.Queues;
using Foundatio.Serializer;
using Xunit;

namespace Exceptionless.Tests.Services;

public sealed class RateNotificationServiceTests : TestWithServices
{
    private const string UserId = "664ec4c1f12e4f2b7a0d5001";
    private const string OtherUserId = "664ec4c1f12e4f2b7a0d5002";
    private static readonly DateTime _startUtc = new(2026, 5, 15, 12, 0, 0, DateTimeKind.Utc);
    private static readonly RateNotification _rule = new() { Events = RateNotificationEvents.Errors, Threshold = 10, WindowMinutes = 5, CooldownMinutes = 60 };

    private readonly Project _project;
    private readonly RateNotificationService _rateNotificationService;
    private readonly IQueue<WorkItemData> _workItemQueue;
    private readonly ITextSerializer _serializer;

    public RateNotificationServiceTests(ITestOutputHelper output) : base(output)
    {
        var projectData = GetService<ProjectData>();
        _project = projectData.GenerateSampleProject();
        _rateNotificationService = GetService<RateNotificationService>();
        _workItemQueue = GetService<IQueue<WorkItemData>>();
        _serializer = GetService<ITextSerializer>();
        TimeProvider.SetUtcNow(_startUtc);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(59)]
    public async Task ProcessEventsAsync_BurstFitsWindow_QueuesRuleWhereverTheMinuteStarts(int startSecond)
    {
        // Arrange
        AddRules(UserId, _rule);
        TimeProvider.SetUtcNow(_startUtc.AddSeconds(startSecond));
        await SendAsync(errors: 9);
        TimeProvider.Advance(TimeSpan.FromMinutes(_rule.WindowMinutes) - TimeSpan.FromSeconds(1));

        // Act
        await SendAsync(errors: 1);

        // Assert
        var workItem = Assert.Single(await DequeueAllAsync());
        Assert.Equal(_project.Id, workItem.ProjectId);
        Assert.Equal(UserId, workItem.UserId);
        Assert.Equal(_rule.GetKey(), workItem.RuleKey);
        Assert.Equal(10, workItem.EventCount);
        Assert.Equal(TimeProvider.GetUtcNow().UtcDateTime, workItem.ReachedUtc);
    }

    [Fact]
    public async Task ProcessEventsAsync_EventsLeaveEachWindow_CountsOnlyRecentEvents()
    {
        // Arrange
        AddRules(UserId, _rule, _rule with { WindowMinutes = 15 }, _rule with { WindowMinutes = 30, Threshold = 11 });
        await SendAsync(errors: 9);
        TimeProvider.Advance(TimeSpan.FromMinutes(_rule.WindowMinutes + 1));

        // Act
        await SendAsync(errors: 1);

        // Assert
        var workItem = Assert.Single(await DequeueAllAsync());
        Assert.Equal((_rule with { WindowMinutes = 15 }).GetKey(), workItem.RuleKey);
    }

    [Fact]
    public async Task ProcessEventsAsync_RulesCountDifferentEvents_CountsErrorsAndAllEventsSeparately()
    {
        // Arrange
        AddRules(UserId, _rule);
        AddRules(OtherUserId, _rule with { Events = RateNotificationEvents.All });

        // Act
        await SendAsync(errors: 4, logs: 6);

        // Assert
        var workItem = Assert.Single(await DequeueAllAsync());
        Assert.Equal(OtherUserId, workItem.UserId);
        Assert.Equal(10, workItem.EventCount);
    }

    [Fact]
    public async Task ProcessEventsAsync_MergedEvent_CountsEveryOccurrence()
    {
        // Arrange
        AddRules(UserId, _rule);
        await SendAsync(errors: 1);

        // Act
        await _rateNotificationService.ProcessEventsAsync(_project, [new PersistentEvent { Type = Event.KnownTypes.Error, Count = 99 }]);

        // Assert
        Assert.Equal(100, Assert.Single(await DequeueAllAsync()).EventCount);
    }

    [Theory]
    [InlineData(59)]
    [InlineData(60, UserId)]
    [InlineData(240, UserId, OtherUserId)]
    public async Task ProcessEventsAsync_SentRule_QueuesAgainOnlyAfterItsCooldown(int minutesSinceSent, params string[] expectedUserIds)
    {
        // Arrange
        AddRules(UserId, _rule);
        AddRules(OtherUserId, _rule with { CooldownMinutes = 240 });
        await _rateNotificationService.MarkSentAsync(_project.Id, UserId, _rule);
        await _rateNotificationService.MarkSentAsync(_project.Id, OtherUserId, _rule);
        TimeProvider.Advance(TimeSpan.FromMinutes(minutesSinceSent));

        // Act
        await SendAsync(errors: 10);

        // Assert
        Assert.Equal(expectedUserIds, (await DequeueAllAsync()).Select(workItem => workItem.UserId));
    }

    [Theory]
    [InlineData(5, 12)]
    [InlineData(7)]
    public async Task ProcessEventsAsync_WorkItemLost_QueuesAgainOnlyWhileTheBurstIsInTheWindow(int minutesSinceBurst, params int[] expectedEventCounts)
    {
        // Arrange
        AddRules(UserId, _rule);
        TimeProvider.SetUtcNow(_startUtc.AddSeconds(59));
        await SendAsync(errors: 10);
        await SendAsync(errors: 1);
        var lostWorkItems = await DequeueAllAsync();
        TimeProvider.Advance(TimeSpan.FromMinutes(minutesSinceBurst));

        // Act
        await SendAsync(errors: 1);

        // Assert
        Assert.Equal(10, Assert.Single(lostWorkItems).EventCount);
        Assert.Equal(expectedEventCounts, (await DequeueAllAsync()).Select(workItem => (int)workItem.EventCount));
    }

    [Fact]
    public async Task ProcessEventsAsync_QueueFails_QueuesTheRuleWithTheNextEvent()
    {
        // Arrange
        AddRules(UserId, _rule);
        Exception? failure;
        using (_workItemQueue.Enqueuing.AddSyncHandler((_, _) => throw new InvalidOperationException("The queue is unavailable.")))
        {
            failure = await Record.ExceptionAsync(() => SendAsync(errors: 10));
        }

        // Act
        await SendAsync(errors: 1);

        // Assert
        Assert.IsType<InvalidOperationException>(failure);
        Assert.Equal(11, Assert.Single(await DequeueAllAsync()).EventCount);
    }

    [Fact]
    public async Task ProcessEventsAsync_FirstEnqueueFails_StillCountsAndQueuesTheOtherRules()
    {
        // Arrange
        var otherErrorRule = _rule with { Threshold = 5 };
        var allRule = _rule with { Events = RateNotificationEvents.All };
        AddRules(UserId, _rule, otherErrorRule, allRule);
        int enqueueAttempts = 0;
        using var failFirstEnqueue = _workItemQueue.Enqueuing.AddSyncHandler((_, _) =>
        {
            if (++enqueueAttempts is 1)
                throw new InvalidOperationException("The queue is unavailable.");
        });

        // Act
        var failure = await Record.ExceptionAsync(() => SendAsync(errors: 100));
        var workItems = await DequeueAllAsync();

        // Assert
        Assert.IsType<InvalidOperationException>(failure);
        Assert.Equal([(otherErrorRule.GetKey(), 100L), (allRule.GetKey(), 100L)], workItems.Select(workItem => (workItem.RuleKey, workItem.EventCount)));
    }

    private void AddRules(string userId, params List<RateNotification> rules)
    {
        _project.NotificationSettings[userId] = new NotificationSettings { RateNotifications = rules };
    }

    private Task SendAsync(int errors, int logs = 0)
    {
        return _rateNotificationService.ProcessEventsAsync(_project,
        [
            .. Enumerable.Range(0, errors).Select(_ => new PersistentEvent { Type = Event.KnownTypes.Error }),
            .. Enumerable.Range(0, logs).Select(_ => new PersistentEvent { Type = Event.KnownTypes.Log })
        ]);
    }

    private async Task<List<RateNotificationWorkItem>> DequeueAllAsync()
    {
        var workItems = new List<RateNotificationWorkItem>();
        while (await _workItemQueue.DequeueAsync(TimeSpan.Zero) is { } entry)
        {
            workItems.Add(_serializer.Deserialize<RateNotificationWorkItem>(entry.Value.Data)!);
            await entry.CompleteAsync();
        }

        return workItems;
    }
}
