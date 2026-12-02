using Exceptionless.Core.Extensions;
using Exceptionless.Core.Messaging.Models;
using Exceptionless.Core.Models;
using Exceptionless.DateTimeExtensions;
using Foundatio.Caching;
using Foundatio.Messaging;
using Foundatio.Repositories;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Services;

public partial class UsageService
{

    /// <summary>
    /// Calculates the complete organization and explicit project allowance
    /// from the models already loaded by the ingestion job.
    /// </summary>
    public async Task<EventIngestAllowance> GetEventIngestAllowanceAsync(Organization organization, Project project)
    {
        ArgumentNullException.ThrowIfNull(organization);
        ArgumentNullException.ThrowIfNull(project);
        if (!String.Equals(project.OrganizationId, organization.Id, StringComparison.Ordinal))
            throw new ArgumentException("The project does not belong to the organization.", nameof(project));

        int maxEventsPerMonth = organization.GetMaxEventsPerMonthWithBonus(_timeProvider);
        int effectiveProjectLimit = GetEffectiveProjectLimit(project, maxEventsPerMonth);

        // This is the common self-hosted/unlimited path: no cache or repository reads are needed.
        if (maxEventsPerMonth < 0 && effectiveProjectLimit < 0)
            return EventIngestAllowance.Unlimited;

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var totals = await GetAcceptedUsageTotalsAsync(utcNow, organization, project);

        return CalculateEventIngestAllowance(maxEventsPerMonth, effectiveProjectLimit, totals);
    }

    private EventIngestAllowance CalculateEventIngestAllowance(int maxEventsPerMonth, int effectiveProjectLimit, AcceptedUsageTotals totals)
    {
        int organizationEventsLeft = GetOrganizationEventsLeft(maxEventsPerMonth, totals.OrganizationTotal, totals.OrganizationCurrentBucket);
        if (organizationEventsLeft <= 0)
        {
            return new EventIngestAllowance
            {
                EventsLeft = 0,
                IsOverOrganizationLimit = true,
                EffectiveProjectLimit = effectiveProjectLimit
            };
        }

        int projectEventsLeft = effectiveProjectLimit < 0
            ? Int32.MaxValue
            : Math.Max(0, effectiveProjectLimit - totals.ProjectTotal);
        if (projectEventsLeft <= 0)
        {
            return new EventIngestAllowance
            {
                EventsLeft = 0,
                IsOverProjectLimit = true,
                EffectiveProjectLimit = effectiveProjectLimit
            };
        }

        return new EventIngestAllowance
        {
            EventsLeft = Math.Min(organizationEventsLeft, projectEventsLeft),
            EffectiveProjectLimit = effectiveProjectLimit
        };
    }

    public async Task<EventIngestAllowance> GetEventIngestAllowanceAsync(string organizationId, string projectId)
    {
        var organizationTask = _organizationRepository.GetByIdAsync(organizationId, o => o.Cache());
        var projectTask = _projectRepository.GetByIdAsync(projectId, o => o.Cache());
        await Task.WhenAll(organizationTask, projectTask);

        var organization = await organizationTask ?? throw new UsageServiceException($"Organization '{organizationId}' not found.");
        var project = await projectTask ?? throw new UsageServiceException($"Project '{projectId}' not found.");
        return await GetEventIngestAllowanceAsync(organization, project);
    }

    public int GetEffectiveProjectLimit(Project project, Organization organization)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(organization);
        return GetEffectiveProjectLimit(project.IngestLimit, organization.GetMaxEventsPerMonthWithBonus(_timeProvider));
    }

    public int GetEffectiveProjectLimit(ProjectIngestLimit? ingestLimit, Organization organization)
    {
        ArgumentNullException.ThrowIfNull(organization);
        return GetEffectiveProjectLimit(ingestLimit, organization.GetMaxEventsPerMonthWithBonus(_timeProvider));
    }

    private static int GetEffectiveProjectLimit(Project project, int maxEventsPerMonth)
    {
        return GetEffectiveProjectLimit(project.IngestLimit, maxEventsPerMonth);
    }

    private static int GetEffectiveProjectLimit(ProjectIngestLimit? ingestLimit, int maxEventsPerMonth)
    {
        if (ingestLimit is null)
            return -1;

        if (ingestLimit.Type is ProjectIngestLimitType.Fixed)
        {
            if (ingestLimit.FixedLimit is not > 0)
                return -1;

            return maxEventsPerMonth < 0
                ? ingestLimit.FixedLimit.Value
                : Math.Min(ingestLimit.FixedLimit.Value, maxEventsPerMonth);
        }

        if (ingestLimit.Type is not ProjectIngestLimitType.PercentOfOrganizationLimit ||
            ingestLimit.PercentOfOrganizationLimit is not > 0 or > 100 ||
            maxEventsPerMonth < 0)
            return -1;

        return Math.Min(maxEventsPerMonth, decimal.ToInt32(decimal.Ceiling(maxEventsPerMonth * ingestLimit.PercentOfOrganizationLimit.Value / 100m)));
    }

    private async Task<AcceptedUsageTotals> GetAcceptedUsageTotalsAsync(DateTime utcNow, Organization organization, Project project)
    {
        string organizationTotalKey = GetTotalCacheKey(utcNow, organization.Id);
        string projectTotalKey = GetTotalCacheKey(utcNow, organization.Id, project.Id);
        string organizationCurrentKey = GetBucketTotalCacheKey(utcNow, organization.Id);
        string projectCurrentKey = GetBucketTotalCacheKey(utcNow, organization.Id, project.Id);
        string organizationPreviousKey = GetBucketTotalCacheKey(utcNow.Subtract(_bucketSize), organization.Id);
        string projectPreviousKey = GetBucketTotalCacheKey(utcNow.Subtract(_bucketSize), organization.Id, project.Id);

        var values = await _cache.GetAllAsync<int>([
            organizationTotalKey,
            projectTotalKey,
            organizationCurrentKey,
            projectCurrentKey,
            organizationPreviousKey,
            projectPreviousKey
        ]);

        int organizationCurrent = GetCachedValue(values, organizationCurrentKey);
        int projectCurrent = GetCachedValue(values, projectCurrentKey);
        bool includePreviousBucket = GetTotalBucket(utcNow) == GetTotalBucket(utcNow.Subtract(_bucketSize));
        int organizationTotal = GetCachedValue(values, organizationTotalKey, organization.GetCurrentUsage(_timeProvider).Total)
            + organizationCurrent
            + (includePreviousBucket ? GetCachedValue(values, organizationPreviousKey) : 0);
        int projectTotal = GetCachedValue(values, projectTotalKey, project.GetCurrentUsage(_timeProvider).Total)
            + projectCurrent
            + (includePreviousBucket ? GetCachedValue(values, projectPreviousKey) : 0);

        return new AcceptedUsageTotals(organizationTotal, projectTotal, organizationCurrent);
    }

    private static int GetCachedValue(IDictionary<string, CacheValue<int>> values, string key, int defaultValue = 0)
    {
        return values.TryGetValue(key, out var value) && value.HasValue ? value.Value : defaultValue;
    }

    private int GetOrganizationEventsLeft(int maxEventsPerMonth, int currentTotal, int currentBucketTotal)
    {
        if (maxEventsPerMonth < 0)
            return Int32.MaxValue;

        int monthlyEventsLeft = Math.Max(0, maxEventsPerMonth - currentTotal);
        int bucketEventsLeft = Math.Max(0, GetBucketEventLimit(maxEventsPerMonth) - currentBucketTotal);
        return Math.Min(monthlyEventsLeft, bucketEventsLeft);
    }

    public async Task EvaluateBudgetAlertsAfterSettingsChangeAsync(Organization organization, IReadOnlyCollection<int> thresholds)
    {
        if (organization.BudgetAlertSettings is not { Enabled: true } || thresholds.Count == 0)
            return;

        int maxEventsPerMonth = organization.GetMaxEventsPerMonthWithBonus(_timeProvider);
        if (maxEventsPerMonth <= 0)
            return;

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        string totalKey = GetTotalCacheKey(utcNow, organization.Id);
        string currentKey = GetBucketTotalCacheKey(utcNow, organization.Id);
        string previousKey = GetBucketTotalCacheKey(utcNow.Subtract(_bucketSize), organization.Id);
        var values = await _cache.GetAllAsync<int>([totalKey, currentKey, previousKey]);
        bool includePreviousBucket = GetTotalBucket(utcNow) == GetTotalBucket(utcNow.Subtract(_bucketSize));
        int currentTotal = GetCachedValue(values, totalKey, organization.GetCurrentUsage(_timeProvider).Total)
            + GetCachedValue(values, currentKey)
            + (includePreviousBucket ? GetCachedValue(values, previousKey) : 0);

        await PublishCrossedBudgetAlertsAsync(organization, 0, currentTotal, maxEventsPerMonth, thresholds);
    }

    private async Task PublishCrossedBudgetAlertsAsync(Organization organization, int previousTotal, int currentTotal, int maxEventsPerMonth, IReadOnlyCollection<int>? thresholds = null)
    {
        if (organization.BudgetAlertSettings is not { Enabled: true, Thresholds: not null } || maxEventsPerMonth <= 0)
            return;

        thresholds ??= organization.BudgetAlertSettings.Thresholds;
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        foreach (int threshold in thresholds.Order())
        {
            if (threshold is <= 0 or >= 100)
                continue;

            int thresholdEventCount = GetBudgetThresholdEventCount(maxEventsPerMonth, threshold);
            if (previousTotal >= thresholdEventCount || currentTotal < thresholdEventCount)
                continue;

            string alertSentKey = GetBudgetAlertSentKey(utcNow, organization.Id, threshold);
            bool alertClaimed = false;
            try
            {
                var alertTtl = utcNow.EndOfMonth() - utcNow + TimeSpan.FromDays(1);
                alertClaimed = await _cache.AddAsync(alertSentKey, true, alertTtl);
                if (!alertClaimed)
                    continue;

                await _messagePublisher.PublishAsync(new OrganizationBudgetAlert
                {
                    OrganizationId = organization.Id,
                    Threshold = threshold,
                    ThresholdEventCount = thresholdEventCount,
                    CurrentEventCount = currentTotal,
                    EventLimit = maxEventsPerMonth,
                    UsagePeriod = GetTotalBucket(utcNow)
                });
            }
            catch (Exception ex)
            {
                if (alertClaimed)
                {
                    try
                    {
                        await _cache.RemoveAsync(alertSentKey);
                    }
                    catch (Exception cleanupException)
                    {
                        _logger.LogWarning(cleanupException, "Failed to release budget alert {Threshold}% claim for organization {OrganizationId}: {Message}", threshold, organization.Id, ex.Message);
                    }
                }

                _logger.LogError(ex, "Failed to publish budget alert {Threshold}% for organization {OrganizationId}: {Message}", threshold, organization.Id, ex.Message);
            }
        }
    }

    internal static int GetBudgetThresholdEventCount(int eventLimit, int threshold)
    {
        return checked((int)((threshold * (long)eventLimit + 99) / 100));
    }

    private sealed record AcceptedUsageTotals(int OrganizationTotal, int ProjectTotal, int OrganizationCurrentBucket);
}
