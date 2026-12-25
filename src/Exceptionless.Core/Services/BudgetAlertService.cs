using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.DateTimeExtensions;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Queues;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Services;

/// <summary>
/// Decides which budget alerts an organization is due this month and remembers which were sent.
/// </summary>
/// <remarks>
/// An alert stays due until the worker has queued every email and marks it sent, so each usage save is another chance
/// to recover a lost work item. A crash can repeat an email, but it cannot drop an alert for the rest of the month.
/// An alert that was not sent before the month ended is dropped because the allowance has reset.
/// </remarks>
public class BudgetAlertService(IQueue<WorkItemData> workItemQueue, ICacheClient cacheClient, TimeProvider timeProvider, ILogger<BudgetAlertService> logger)
{
    // Longer than any month, so a marker always outlives the month in its key.
    private static readonly TimeSpan _sentMarkerLifetime = TimeSpan.FromDays(32);

    /// <summary>
    /// Queues every due alert. Failures are logged instead of thrown because the next usage save tries again.
    /// </summary>
    public async Task EnqueueDueAlertsAsync(Organization organization)
    {
        try
        {
            foreach (var alert in await GetDueAlertsAsync(organization))
                await workItemQueue.EnqueueAsync(new OrganizationBudgetAlertWorkItem { OrganizationId = organization.Id, Threshold = alert.Threshold });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to queue budget alerts for organization {OrganizationId}: {Message}", organization.Id, ex.Message);
        }
    }

    /// <summary>
    /// Gets the enabled thresholds that this month's saved usage has reached and that were not sent yet.
    /// </summary>
    public async Task<IReadOnlyCollection<OrganizationBudgetAlert>> GetDueAlertsAsync(Organization organization)
    {
        if (organization.BudgetAlertSettings is not { Enabled: true } settings)
            return [];

        int eventLimit = organization.GetMaxEventsPerMonthWithBonus(timeProvider);
        if (eventLimit <= 0)
            return [];

        var monthUtc = timeProvider.GetUtcNow().UtcDateTime.StartOfMonth();
        int currentEventCount = organization.GetUsage(monthUtc, timeProvider).Total;
        var reached = settings.Thresholds
            .Where(threshold => currentEventCount >= GetThresholdEventCount(eventLimit, threshold))
            .Select(threshold => new OrganizationBudgetAlert
            {
                MonthUtc = monthUtc,
                Threshold = threshold,
                CurrentEventCount = currentEventCount,
                EventLimit = eventLimit
            })
            .ToDictionary(alert => GetSentKey(organization.Id, alert));
        if (reached.Count == 0)
            return [];

        var sent = await cacheClient.GetAllAsync<bool>(reached.Keys);
        return reached.Where(pair => !sent[pair.Key].HasValue).Select(pair => pair.Value).ToArray();
    }

    public Task<bool> IsSentToUserAsync(string organizationId, OrganizationBudgetAlert alert, string userId)
    {
        return cacheClient.ExistsAsync(GetSentKey(organizationId, alert, userId));
    }

    public Task MarkSentToUserAsync(string organizationId, OrganizationBudgetAlert alert, string userId)
    {
        return cacheClient.SetAsync(GetSentKey(organizationId, alert, userId), true, _sentMarkerLifetime);
    }

    public Task MarkSentAsync(string organizationId, OrganizationBudgetAlert alert)
    {
        return cacheClient.SetAsync(GetSentKey(organizationId, alert), true, _sentMarkerLifetime);
    }

    /// <summary>
    /// Gets the event count at which usage reaches the threshold, rounded up to a whole event.
    /// </summary>
    internal static int GetThresholdEventCount(int eventLimit, int threshold)
    {
        return (int)(((long)eventLimit * threshold + 99) / 100);
    }

    private static string GetSentKey(string organizationId, OrganizationBudgetAlert alert, string? userId = null)
    {
        string key = $"Organization:{organizationId}:budget-alert:{alert.Threshold}:{alert.MonthUtc:yyyyMM}:sent";
        return userId is null ? key : $"{key}:{userId}";
    }
}
