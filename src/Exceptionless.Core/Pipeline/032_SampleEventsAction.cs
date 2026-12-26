using Exceptionless.Core.Extensions;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Services;
using Exceptionless.Core.Utility;
using Foundatio.Caching;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Pipeline;

/// <summary>
/// Blocks most events of a sampled project while it sends so many that its organization would be throttled.
/// </summary>
/// <remarks>
/// Throttling stops every project in the organization once the events of a five-minute window are used up. A sampled project
/// stores everything until it has used half of them, then one in 20 events until it has used three quarters, then none.
/// Important events are stored even then. This runs after stacking, because only then is it known which events are important.
/// </remarks>
[Priority(32)]
public class SampleEventsAction(UsageService usageService, ICacheClient cacheClient, SemanticVersionParser semanticVersionParser, AppOptions options, ILoggerFactory loggerFactory) : EventPipelineActionBase(options, loggerFactory)
{
    private const int SampleInterval = 20;

    public override async Task ProcessBatchAsync(ICollection<EventContext> contexts)
    {
        var first = contexts.First();
        if (!first.Project.EventSamplingEnabled || first.EventPostInfo is not EventPost { SkipSampling: false } post)
            return;

        if (usageService.GetThrottledBucket(first.Organization) is not var (bucket, eventLimit))
            return;

        // A retry can't tell which events were important, so it stores them all.
        post.SkipSampling = true;

        try
        {
            // Count every event before choosing any, so workers that choose at the same time can't use the same part of the window.
            string key = $"usage:{bucket}:{first.Organization.Id}:{first.Project.Id}:sampling";
            long used = await cacheClient.IncrementAsync(key, contexts.Count, TimeSpan.FromHours(8)) - contexts.Count;

            // One event sends the notification, but the stack stays pending until the whole batch is saved.
            var pendingStacks = new HashSet<string>();
            foreach (var ctx in contexts)
            {
                bool isStored = used < eventLimit / 2
                    || IsImportant(ctx)
                    || (IsNotificationPending(ctx) && pendingStacks.Add(ctx.Event.StackId))
                    || (used < eventLimit * 3 / 4 && Random.Shared.Next(SampleInterval) == 0);
                if (isStored)
                    used++;
                else
                    ctx.IsBlocked = ctx.IsCancelled = true;
            }

            int blocked = contexts.Count(c => c.IsBlocked);
            if (blocked > 0)
                await cacheClient.DecrementAsync(key, blocked, TimeSpan.FromHours(8));
        }
        catch (Exception ex)
        {
            // Retrying the post would report its new stacks as existing ones, so store the events that were not blocked yet.
            _logger.LogError(ex, "Error sampling events: {Message}", ex.Message);
        }
    }

    private bool IsImportant(EventContext ctx)
    {
        return ctx.IsNew || ctx.IsRegression || ctx.Event.IsCritical() || ctx.Event.IsSessionStart() || ctx.Event.IsSessionEnd();
    }

    /// <summary>
    /// A stack that was new or regressed in an environment that does not notify is reported by its first event in one that does.
    /// </summary>
    private bool IsNotificationPending(EventContext ctx)
    {
        return ctx.Stack is { AllowNotifications: true } stack
            && (stack.IsNewNotificationPending || (stack.IsRegressionNotificationPending && QueueNotificationAction.IsAfterFix(ctx, semanticVersionParser)))
            && ctx.Organization.HasPremiumFeatures
            && ctx.Project.ShouldNotifyForEnvironment(ctx.Event.Environment);
    }
}
