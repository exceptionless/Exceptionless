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
/// The last alert is kept with its event count, so a raised allowance makes a threshold due again only if that count is
/// below it now, and a lowered allowance still sends a higher threshold.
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
        int eventLimit = organization.GetMaxEventsPerMonthWithBonus(timeProvider);
        if (eventLimit <= 0)
            return null;

        var monthUtc = timeProvider.GetUtcNow().UtcDateTime.StartOfMonth();
        int currentEventCount = organization.GetUsage(monthUtc, timeProvider).Total;
        int threshold = organization.BudgetAlertThresholds.LastOrDefault(t => IsReached(currentEventCount, t));
        if (threshold == 0)
            return null;

        var lastAlert = await cacheClient.GetAsync<OrganizationBudgetAlert?>(GetSentKey(organization.Id, monthUtc), null);
        if (lastAlert is not null && threshold <= lastAlert.Threshold && IsReached(lastAlert.CurrentEventCount, threshold))
            return null;

        return new OrganizationBudgetAlert
        {
            MonthUtc = monthUtc,
            Threshold = threshold,
            CurrentEventCount = currentEventCount,
            EventLimit = eventLimit
        };

        bool IsReached(long eventCount, int percentage) => eventCount * 100 >= (long)eventLimit * percentage;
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
        return cacheClient.SetAsync(GetSentKey(organizationId, alert.MonthUtc), alert, _sentMarkerLifetime);
    }

    private static string GetSentKey(string organizationId, DateTime monthUtc)
    {
        return $"Organization:{organizationId}:budget-alert:{monthUtc:yyyyMM}:sent";
    }

    private static string GetSentKey(string organizationId, OrganizationBudgetAlert alert, string userId)
    {
        return $"{GetSentKey(organizationId, alert.MonthUtc)}:{alert.EventLimit}:{alert.Threshold}:{userId}";
    }
}
