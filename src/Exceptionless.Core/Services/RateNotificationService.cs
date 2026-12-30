using System.Runtime.ExceptionServices;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.DateTimeExtensions;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Queues;

namespace Exceptionless.Core.Services;

/// <summary>
/// Counts events for rate notification rules, queues the rules that reach their threshold, and remembers which were sent.
/// </summary>
/// <remarks>
/// The count in a window only rises when an event arrives, so checking on arrival finds every burst without a scheduled job.
/// Events count when they are processed, so a queue backlog that drains quickly can count as a burst.
/// The cooldown starts only when the worker has queued the email and marks it sent. A later event therefore recovers a lost
/// work item, but only while the burst is still in the window. After that, the rule needs a new burst.
/// A crash can repeat an email, but it cannot start a cooldown without one.
/// </remarks>
public class RateNotificationService(IQueue<WorkItemData> workItemQueue, ICacheClient cacheClient, TimeProvider timeProvider)
{
    private static readonly TimeSpan _bucketSize = TimeSpan.FromMinutes(1);

    // Longer than any window.
    private static readonly TimeSpan _bucketLifetime = TimeSpan.FromHours(1);

    // A day longer than any cooldown, so a work item that was delayed or delivered twice still finds the marker.
    private static readonly TimeSpan _sentMarkerLifetime = TimeSpan.FromDays(2);

    // Queues a due rule once instead of on every batch of events, and again if it is still due after this long.
    private static readonly TimeSpan _queueInterval = TimeSpan.FromMinutes(1);

    // The shortest cooldown.
    private static readonly TimeSpan _pauseInterval = TimeSpan.FromHours(1);

    /// <summary>
    /// Counts the events and queues every rule that reached its threshold and is not cooling down.
    /// </summary>
    public async Task ProcessEventsAsync(Project project, IReadOnlyCollection<PersistentEvent> events)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(events);

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var rules = project.NotificationSettings
            .SelectMany(settings => settings.Value.RateNotifications ?? Enumerable.Empty<RateNotification>(), (settings, rule) => (UserId: settings.Key, Rule: rule));
        ExceptionDispatchInfo? queueFailure = null;

        foreach (var group in rules.GroupBy(r => r.Rule.Events))
        {
            // Clients can merge repeated events into one event with a count.
            long count = events.Where(ev => group.Key is RateNotificationEvents.All || ev.IsError()).Sum(ev => (long)(ev.Count ?? 1));
            if (count <= 0)
                continue;

            var windowCounts = await IncrementAsync(project.Id, group.Key, count, group.Select(r => r.Rule.WindowMinutes).ToHashSet(), utcNow);
            var reached = group
                .Where(r => windowCounts[r.Rule.WindowMinutes] >= r.Rule.Threshold)
                .ToDictionary(r => GetSentKey(project.Id, r.UserId, r.Rule));
            if (reached.Count is 0)
                continue;

            var sentUtc = await cacheClient.GetAllAsync<DateTime>(reached.Keys);
            foreach (var (sentKey, (userId, rule)) in reached.Where(r => !IsCoolingDown(r.Value.Rule, sentUtc[r.Key], utcNow)))
            {
                string queuedKey = GetQueuedKey(sentKey);
                if (!await cacheClient.AddAsync(queuedKey, true, _queueInterval))
                    continue;

                try
                {
                    await workItemQueue.EnqueueAsync(new RateNotificationWorkItem
                    {
                        ProjectId = project.Id,
                        UserId = userId,
                        RuleKey = rule.GetKey(),
                        EventCount = windowCounts[rule.WindowMinutes],
                        ReachedUtc = utcNow
                    });
                }
                catch (Exception ex)
                {
                    // Let the next event queue the rule. These events are never checked again, so the other rules must still count them.
                    await cacheClient.RemoveAsync(queuedKey);
                    queueFailure ??= ExceptionDispatchInfo.Capture(ex);
                }
            }
        }

        queueFailure?.Throw();
    }

    /// <summary>
    /// Whether the rule was cooling down when it reached its threshold. This includes a work item that was already sent.
    /// </summary>
    public async Task<bool> IsCoolingDownAsync(string projectId, string userId, RateNotification rule, DateTime reachedUtc)
    {
        ArgumentException.ThrowIfNullOrEmpty(projectId);
        ArgumentException.ThrowIfNullOrEmpty(userId);
        ArgumentNullException.ThrowIfNull(rule);

        return IsCoolingDown(rule, await cacheClient.GetAsync<DateTime>(GetSentKey(projectId, userId, rule)), reachedUtc);
    }

    public Task MarkSentAsync(string projectId, string userId, RateNotification rule)
    {
        ArgumentException.ThrowIfNullOrEmpty(projectId);
        ArgumentException.ThrowIfNullOrEmpty(userId);
        ArgumentNullException.ThrowIfNull(rule);

        return cacheClient.SetAsync(GetSentKey(projectId, userId, rule), timeProvider.GetUtcNow().UtcDateTime, _sentMarkerLifetime);
    }

    /// <summary>
    /// Stops queueing the rule for an hour, for a user who cannot receive email. The cooldown only starts when an email is sent.
    /// </summary>
    public Task PauseAsync(string projectId, string userId, RateNotification rule)
    {
        ArgumentException.ThrowIfNullOrEmpty(projectId);
        ArgumentException.ThrowIfNullOrEmpty(userId);
        ArgumentNullException.ThrowIfNull(rule);

        return cacheClient.SetAsync(GetQueuedKey(GetSentKey(projectId, userId, rule)), true, _pauseInterval);
    }

    /// <summary>
    /// Adds the events to the current minute and gets the total for each window. The oldest minute counts in full, so a
    /// burst that fits the window is never missed.
    /// </summary>
    private async Task<Dictionary<int, long>> IncrementAsync(string projectId, RateNotificationEvents events, long count, IReadOnlySet<int> windows, DateTime utcNow)
    {
        var currentMinuteUtc = utcNow.Floor(_bucketSize);
        string[] keys = Enumerable.Range(0, windows.Max() + 1)
            .Select(minutesAgo => $"Project:{projectId}:rate-notification:{events}:{currentMinuteUtc.AddMinutes(-minutesAgo):yyyyMMddHHmm}")
            .ToArray();

        await cacheClient.IncrementAsync(keys[0], count, _bucketLifetime);
        var buckets = await cacheClient.GetAllAsync<long>(keys);
        return windows.ToDictionary(window => window, window => keys.Take(window + 1).Sum(key => buckets[key] is { HasValue: true } bucket ? bucket.Value : 0));
    }

    private static bool IsCoolingDown(RateNotification rule, CacheValue<DateTime> sentUtc, DateTime utcNow)
    {
        return sentUtc.HasValue && sentUtc.Value.AddMinutes(rule.CooldownMinutes).IsAfter(utcNow);
    }

    private static string GetSentKey(string projectId, string userId, RateNotification rule)
    {
        return $"Project:{projectId}:rate-notification:{userId}:{rule.GetKey()}:sent";
    }

    private static string GetQueuedKey(string sentKey)
    {
        return $"{sentKey}:queued";
    }
}
