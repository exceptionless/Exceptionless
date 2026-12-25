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
    /// Gets the highest enabled threshold that this month's saved usage has reached, unless it was already sent.
    /// </summary>
    public async Task<OrganizationBudgetAlert?> GetDueAlertAsync(Organization organization)
    {
        if (organization.BudgetAlertSettings is not { Enabled: true } settings)
            return null;

        int eventLimit = organization.GetMaxEventsPerMonthWithBonus(timeProvider);
        if (eventLimit <= 0)
            return null;

        var monthUtc = timeProvider.GetUtcNow().UtcDateTime.StartOfMonth();
        int currentEventCount = organization.GetUsage(monthUtc, timeProvider).Total;
        int threshold = settings.Thresholds.LastOrDefault(t => currentEventCount >= GetThresholdEventCount(eventLimit, t));
        if (threshold == 0 || await cacheClient.ExistsAsync(GetSentKey(organization.Id, threshold, monthUtc)))
            return null;

        return new OrganizationBudgetAlert
        {
            MonthUtc = monthUtc,
            Threshold = threshold,
            CurrentEventCount = currentEventCount,
            EventLimit = eventLimit
        };
    }

    public Task<bool> IsSentToUserAsync(string organizationId, OrganizationBudgetAlert alert, string userId)
    {
        return cacheClient.ExistsAsync(GetSentKey(organizationId, alert, userId));
    }

    public Task MarkSentToUserAsync(string organizationId, OrganizationBudgetAlert alert, string userId)
    {
        return cacheClient.SetAsync(GetSentKey(organizationId, alert, userId), true, _sentMarkerLifetime);
    }

    /// <summary>
    /// Marks the alert sent along with every lower threshold, because members only need to hear about the highest one.
    /// </summary>
    public Task MarkSentAsync(Organization organization, OrganizationBudgetAlert alert)
    {
        var lowerThresholds = organization.BudgetAlertSettings?.Thresholds.Where(threshold => threshold < alert.Threshold) ?? [];
        return cacheClient.SetAllAsync(lowerThresholds.Append(alert.Threshold).ToDictionary(threshold => GetSentKey(organization.Id, threshold, alert.MonthUtc), _ => true), _sentMarkerLifetime);
    }

    /// <summary>
    /// Gets the event count at which usage reaches the threshold, rounded up to a whole event.
    /// </summary>
    internal static int GetThresholdEventCount(int eventLimit, int threshold)
    {
        return (int)(((long)eventLimit * threshold + 99) / 100);
    }

    private static string GetSentKey(string organizationId, int threshold, DateTime monthUtc)
    {
        return $"Organization:{organizationId}:budget-alert:{threshold}:{monthUtc:yyyyMM}:sent";
    }

    private static string GetSentKey(string organizationId, OrganizationBudgetAlert alert, string userId)
    {
        return $"{GetSentKey(organizationId, alert.Threshold, alert.MonthUtc)}:{userId}";
    }
}
