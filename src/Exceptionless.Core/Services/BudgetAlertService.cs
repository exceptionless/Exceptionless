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
/// Decides whether an organization is due a budget alert this month and remembers which were sent.
/// </summary>
/// <remarks>
/// An alert stays due until the worker has queued every email and marks it sent, so each usage save is another chance
/// to recover a lost work item. A crash can repeat an email, but it cannot drop an alert for the rest of the month.
/// An alert that was not sent before the month ended is dropped because the allowance has reset.
/// The last alert is kept for the organization and for each member. A threshold that its event count already reached is
/// not sent again, unless a changed allowance puts usage past a higher threshold than the one sent.
/// </remarks>
public class BudgetAlertService(IQueue<WorkItemData> workItemQueue, ICacheClient cacheClient, TimeProvider timeProvider, ILogger<BudgetAlertService> logger)
{
    // Longer than any month, so a marker always outlives the month in its key.
    private static readonly TimeSpan _sentMarkerLifetime = TimeSpan.FromDays(32);

    /// <summary>
    /// Queues the due alert, if any. Failures are logged instead of thrown because the next usage save tries again.
    /// </summary>
    public async Task EnqueueDueAlertAsync(Organization organization)
    {
        ArgumentNullException.ThrowIfNull(organization);

        try
        {
            if (await GetDueAlertAsync(organization) is not null)
                await workItemQueue.EnqueueAsync(new OrganizationBudgetAlertWorkItem { OrganizationId = organization.Id });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to queue a budget alert for organization {OrganizationId}: {Message}", organization.Id, ex.Message);
        }
    }

    /// <summary>
    /// Gets the highest threshold that this month's saved usage has reached, unless the last alert already covered it.
    /// </summary>
    public async Task<OrganizationBudgetAlert?> GetDueAlertAsync(Organization organization)
    {
        ArgumentNullException.ThrowIfNull(organization);

        int eventLimit = organization.GetMaxEventsPerMonthWithBonus(timeProvider);
        if (eventLimit <= 0)
            return null;

        var monthUtc = timeProvider.GetUtcNow().UtcDateTime.StartOfMonth();
        int currentEventCount = organization.GetUsage(monthUtc, timeProvider).Total;
        int threshold = organization.BudgetAlertThresholds.LastOrDefault(t => IsReached(currentEventCount, eventLimit, t));
        if (threshold is 0)
            return null;

        var alert = new OrganizationBudgetAlert
        {
            MonthUtc = monthUtc,
            Threshold = threshold,
            CurrentEventCount = currentEventCount,
            EventLimit = eventLimit
        };

        return await IsSentAsync(GetSentKey(organization.Id, monthUtc), alert) ? null : alert;
    }

    public Task<bool> IsSentToUserAsync(string organizationId, OrganizationBudgetAlert alert, string userId)
    {
        ArgumentException.ThrowIfNullOrEmpty(organizationId);
        ArgumentNullException.ThrowIfNull(alert);
        ArgumentException.ThrowIfNullOrEmpty(userId);

        return IsSentAsync(GetSentKey(organizationId, alert.MonthUtc, userId), alert);
    }

    public Task MarkSentToUserAsync(string organizationId, OrganizationBudgetAlert alert, string userId)
    {
        ArgumentException.ThrowIfNullOrEmpty(organizationId);
        ArgumentNullException.ThrowIfNull(alert);
        ArgumentException.ThrowIfNullOrEmpty(userId);

        return cacheClient.SetAsync(GetSentKey(organizationId, alert.MonthUtc, userId), alert, _sentMarkerLifetime);
    }

    public Task MarkSentAsync(string organizationId, OrganizationBudgetAlert alert)
    {
        ArgumentException.ThrowIfNullOrEmpty(organizationId);
        ArgumentNullException.ThrowIfNull(alert);

        return cacheClient.SetAsync(GetSentKey(organizationId, alert.MonthUtc), alert, _sentMarkerLifetime);
    }

    private async Task<bool> IsSentAsync(string sentKey, OrganizationBudgetAlert alert)
    {
        var lastAlert = await cacheClient.GetAsync<OrganizationBudgetAlert?>(sentKey, null);
        return lastAlert is not null
            && IsReached(lastAlert.CurrentEventCount, alert.EventLimit, alert.Threshold)
            && (alert.Threshold <= lastAlert.Threshold || alert.EventLimit == lastAlert.EventLimit);
    }

    private static bool IsReached(long eventCount, long eventLimit, int threshold)
    {
        return eventCount * 100 >= eventLimit * threshold;
    }

    private static string GetSentKey(string organizationId, DateTime monthUtc)
    {
        return $"Organization:{organizationId}:budget-alert:{monthUtc:yyyyMM}:sent";
    }

    private static string GetSentKey(string organizationId, DateTime monthUtc, string userId)
    {
        return $"{GetSentKey(organizationId, monthUtc)}:{userId}";
    }
}
