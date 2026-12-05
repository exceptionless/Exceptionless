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
    private static int GetCachedValue(IDictionary<string, CacheValue<int>> values, string key, int defaultValue = 0)
    {
        return values.TryGetValue(key, out var value) && value.HasValue ? value.Value : defaultValue;
    }

    public async Task EvaluateBudgetAlertsAfterSettingsChangeAsync(Organization organization, IReadOnlyCollection<int> thresholds)
    {
        if (organization.BudgetAlertSettings is not { Enabled: true } || thresholds.Count == 0)
            return;

        int maxEventsPerMonth = organization.GetMaxEventsPerMonthWithBonus(_timeProvider);
        if (maxEventsPerMonth <= 0)
            return;

        await EvaluateBudgetAlertsAsync(organization, _timeProvider.GetUtcNow().UtcDateTime, maxEventsPerMonth, null, thresholds);
    }

    private async Task EvaluateBudgetAlertsAsync(Organization organization, DateTime utcNow, int maxEventsPerMonth,
        int? incrementedBucketTotal, IReadOnlyCollection<int>? thresholds = null)
    {
        int currentTotal = await GetBudgetUsageTotalAsync(organization, utcNow, incrementedBucketTotal);
        await PublishCrossedBudgetAlertsAsync(organization, utcNow, currentTotal, maxEventsPerMonth, thresholds);
    }

    internal async Task<int> GetBudgetUsageTotalAsync(Organization organization, DateTime utcNow, int? incrementedBucketTotal = null)
    {
        string totalKey = GetTotalCacheKey(utcNow, organization.Id);
        string currentKey = GetBucketTotalCacheKey(utcNow, organization.Id);
        var lastSave = await _cache.GetAsync<DateTime>("usage:last-organization-save");
        var firstBucket = lastSave.HasValue ? lastSave.Value.Add(_bucketSize) : utcNow.Subtract(_bucketSize * 5).Floor(_bucketSize);
        if (firstBucket < utcNow.StartOfMonth())
            firstBucket = utcNow.StartOfMonth();

        var pendingKeys = new List<string>();
        for (var bucket = firstBucket; bucket < utcNow.Floor(_bucketSize); bucket = bucket.Add(_bucketSize))
            pendingKeys.Add(GetBucketTotalCacheKey(bucket, organization.Id));

        var values = await _cache.GetAllAsync<int>([totalKey, currentKey, ..pendingKeys]);
        return checked(GetCachedValue(values, totalKey, organization.GetUsage(utcNow, _timeProvider).Total)
            + (incrementedBucketTotal ?? GetCachedValue(values, currentKey))
            + pendingKeys.Sum(key => GetCachedValue(values, key)));
    }

    private async Task PublishCrossedBudgetAlertsAsync(Organization organization, DateTime utcNow, int currentTotal, int maxEventsPerMonth, IReadOnlyCollection<int>? thresholds = null)
    {
        if (organization.BudgetAlertSettings is not { Enabled: true, Thresholds: not null } || maxEventsPerMonth <= 0)
            return;

        thresholds ??= organization.BudgetAlertSettings.Thresholds;
        foreach (int threshold in thresholds.Order())
        {
            if (threshold is <= 0 or >= 100)
                continue;

            int thresholdEventCount = GetBudgetThresholdEventCount(maxEventsPerMonth, threshold);
            if (currentTotal < thresholdEventCount)
                continue;

            string alertSentKey = GetBudgetAlertSentKey(GetTotalBucket(utcNow), organization.Id, threshold);
            string claimId = Guid.NewGuid().ToString("N");
            bool alertClaimed = false;
            try
            {
                var alertTtl = utcNow.EndOfMonth() - utcNow + TimeSpan.FromDays(1);
                alertClaimed = await _cache.AddAsync(alertSentKey, claimId, alertTtl);
                if (!alertClaimed)
                    continue;

                await _messagePublisher.PublishAsync(new OrganizationBudgetAlert
                {
                    OrganizationId = organization.Id,
                    Threshold = threshold,
                    ThresholdEventCount = thresholdEventCount,
                    CurrentEventCount = currentTotal,
                    EventLimit = maxEventsPerMonth,
                    ClaimId = claimId,
                    UsagePeriod = GetTotalBucket(utcNow)
                });
            }
            catch (Exception ex)
            {
                if (alertClaimed)
                {
                    try
                    {
                        await _cache.RemoveIfEqualAsync(alertSentKey, claimId);
                    }
                    catch (Exception cleanupException)
                    {
                        _logger.LogWarning(cleanupException, "Failed to release budget alert {Threshold}% claim for organization {OrganizationId}: {Message}", threshold, organization.Id, cleanupException.Message);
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

    internal Task<bool> ReleaseBudgetAlertClaimAsync(int usagePeriod, string organizationId, int threshold, string? claimId)
    {
        string key = GetBudgetAlertSentKey(usagePeriod, organizationId, threshold);
        // Legacy work items have no ownership token and may be delayed duplicates.
        return claimId is null ? Task.FromResult(false) : _cache.RemoveIfEqualAsync(key, claimId);
    }

    private static string GetBudgetAlertSentKey(int usagePeriod, string organizationId, int threshold) =>
        $"usage:budget-alert:{usagePeriod}:{organizationId}:{threshold}";
}
