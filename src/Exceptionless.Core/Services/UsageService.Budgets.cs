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
    private const int MinimumColdBucketSmartThrottleBatchSize = 100;

    /// <summary>
    /// Calculates the complete organization, explicit project, and automatic smart-throttle allowance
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

        return await CalculateEventIngestAllowanceAsync(utcNow, organization, project, maxEventsPerMonth, effectiveProjectLimit, totals, 0, true);
    }

    private async Task<EventIngestAllowance> CalculateEventIngestAllowanceAsync(DateTime utcNow, Organization organization, Project project,
        int maxEventsPerMonth, int effectiveProjectLimit, AcceptedUsageTotals totals, int submittedEventCount, bool activateSmartThrottle)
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

        var smartThrottle = await GetSmartThrottleResultAsync(utcNow, organization, maxEventsPerMonth, totals, submittedEventCount);
        if (activateSmartThrottle && smartThrottle.IsThrottled && await RecordSmartThrottleAsync(utcNow, organization, project, smartThrottle))
            await PublishSmartThrottleNotificationAsync(utcNow, organization.Id, project.Id, smartThrottle);

        return new EventIngestAllowance
        {
            EventsLeft = Math.Min(organizationEventsLeft, projectEventsLeft),
            EffectiveProjectLimit = effectiveProjectLimit,
            SmartThrottle = smartThrottle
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

    public async Task<SmartThrottleResult> GetSmartThrottleRateAsync(string organizationId, string projectId)
    {
        var organizationTask = _organizationRepository.GetByIdAsync(organizationId, o => o.Cache());
        var projectTask = _projectRepository.GetByIdAsync(projectId, o => o.Cache());
        await Task.WhenAll(organizationTask, projectTask);

        var organization = await organizationTask;
        var project = await projectTask;
        if (organization is null || project is null)
            return SmartThrottleResult.NoThrottle;

        return (await GetEventIngestAllowanceAsync(organization, project)).SmartThrottle;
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

        return new AcceptedUsageTotals(organizationTotal, projectTotal, organizationCurrent, projectCurrent);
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

    private async Task<SmartThrottleResult> GetSmartThrottleResultAsync(DateTime utcNow, Organization organization, int maxEventsPerMonth, AcceptedUsageTotals totals, int submittedEventCount)
    {
        if (!_appOptions.EnableSmartProjectThrottling || maxEventsPerMonth <= 0)
            return SmartThrottleResult.NoThrottle;

        int remainingAllowance = Math.Max(0, maxEventsPerMonth - totals.OrganizationTotal);
        if (remainingAllowance <= 0)
            return SmartThrottleResult.NoThrottle;

        double windowsLeft = Math.Max(1, Math.Ceiling((utcNow.EndOfMonth() - utcNow).TotalMinutes / _bucketSize.TotalMinutes));
        double sustainableWindowAllowance = remainingAllowance / windowsLeft * 10;
        bool isColdBucket = totals.OrganizationCurrentBucket == 0 && totals.ProjectCurrentBucket == 0;
        // Do not turn a normal small first post into a 5% sample merely because it belongs to one
        // project. The explicit organization/project allowance still caps it; smart throttling is
        // reserved for meaningfully noisy cold-bucket batches.
        if (isColdBucket && submittedEventCount < MinimumColdBucketSmartThrottleBatchSize)
            return SmartThrottleResult.NoThrottle;

        int projectedOrganizationCurrentBucket = checked(totals.OrganizationCurrentBucket + submittedEventCount);
        int projectedProjectCurrentBucket = checked(totals.ProjectCurrentBucket + submittedEventCount);
        if (projectedOrganizationCurrentBucket < sustainableWindowAllowance * 0.8 || projectedProjectCurrentBucket <= 0)
            return SmartThrottleResult.NoThrottle;

        int projectCount = (int)Math.Max(1, (await _projectRepository.GetCountByOrganizationIdAsync(organization.Id)).Total);
        if (projectCount <= 1)
            return SmartThrottleResult.NoThrottle;

        double fairShareWindowAllowance = sustainableWindowAllowance / projectCount;
        double fairShareRatio = fairShareWindowAllowance > 0 ? projectedProjectCurrentBucket / fairShareWindowAllowance : Double.PositiveInfinity;
        if (fairShareRatio <= 2)
            return SmartThrottleResult.NoThrottle;

        var result = new SmartThrottleResult
        {
            IsThrottled = true,
            SampleRate = SmartThrottleResult.DefaultSampleRate,
            ProjectShare = (double)(totals.ProjectTotal + submittedEventCount) / Math.Max(1, totals.OrganizationTotal + submittedEventCount),
            FairShareRatio = fairShareRatio,
            CurrentProjectUsage = totals.ProjectTotal + submittedEventCount,
            FairShareLimit = maxEventsPerMonth / projectCount
        };
        return result;
    }

    private async Task<bool> RecordSmartThrottleAsync(DateTime utcNow, Organization organization, Project project, SmartThrottleResult result)
    {
        string stateKey = GetProjectSmartThrottleKey(utcNow, organization.Id, project.Id);
        bool isNewTransition;
        try
        {
            isNewTransition = await _cache.AddAsync(stateKey, result, _bucketSize + TimeSpan.FromMinutes(1));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to record smart throttle state for project {ProjectId}: {Message}", project.Id, ex.Message);
            return false;
        }

        if (isNewTransition)
        {
            _logger.LogInformation("Smart project throttling activated for {OrganizationId}/{ProjectId} at {SampleRate:P0}; project usage {ProjectUsage}, fair-share limit {FairShareLimit}",
                organization.Id, project.Id, result.SampleRate, result.CurrentProjectUsage, result.FairShareLimit);
        }

        return true;
    }

    private async Task PublishSmartThrottleNotificationAsync(DateTime utcNow, string organizationId, string projectId, SmartThrottleResult result)
    {
        string notificationKey = GetSmartThrottleNotificationKey(utcNow, organizationId, projectId);
        var bucketStart = utcNow.Floor(_bucketSize);
        int claim = bucketStart.ToEpoch();
        bool notificationClaimed = false;
        try
        {
            // Reserve publication for this bucket. The delivery handler extends it after processing.
            var notificationTtl = bucketStart.Add(_bucketSize) - utcNow;
            notificationClaimed = await _cache.AddAsync(notificationKey, claim, notificationTtl);
            if (!notificationClaimed)
                return;

            await _messagePublisher.PublishAsync(new ProjectSmartThrottleApplied
            {
                OrganizationId = organizationId,
                ProjectId = projectId,
                SampleRate = result.SampleRate,
                CurrentEventCount = result.CurrentProjectUsage,
                EventLimit = result.FairShareLimit,
                UsagePeriod = GetTotalBucket(utcNow)
            });
        }
        catch (Exception ex)
        {
            if (notificationClaimed)
            {
                try
                {
                    await _cache.RemoveIfEqualAsync(notificationKey, claim);
                }
                catch (Exception cleanupException)
                {
                    _logger.LogWarning(cleanupException, "Failed to release smart throttle notification claim for project {ProjectId}: {Message}", projectId, cleanupException.Message);
                }
            }

            _logger.LogError(ex, "Failed to publish smart throttle notification for project {ProjectId}: {Message}", projectId, ex.Message);
        }
    }

    public async Task<IReadOnlyDictionary<string, SmartThrottleResult>> GetProjectSmartThrottleStatesAsync(IReadOnlyCollection<(string OrganizationId, string ProjectId)> projects)
    {
        if (!_appOptions.EnableSmartProjectThrottling || projects.Count == 0)
            return new Dictionary<string, SmartThrottleResult>();

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var keysByProjectId = projects.ToDictionary(
            project => project.ProjectId,
            project => GetProjectSmartThrottleKey(utcNow, project.OrganizationId, project.ProjectId));
        var values = await _cache.GetAllAsync<SmartThrottleResult>(keysByProjectId.Values);

        return keysByProjectId
            .Where(pair => values.TryGetValue(pair.Value, out var value) && value.HasValue && value.Value.IsThrottled)
            .ToDictionary(pair => pair.Key, pair => values[pair.Value].Value);
    }

    internal async Task<SmartThrottleResult> GetActiveProjectSmartThrottleAsync(Organization organization, Project project)
    {
        if (!_appOptions.EnableSmartProjectThrottling || project.OrganizationId != organization.Id)
            return SmartThrottleResult.NoThrottle;

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var state = await _cache.GetAsync<SmartThrottleResult>(GetProjectSmartThrottleKey(utcNow, organization.Id, project.Id));
        int maxEvents = organization.GetMaxEventsPerMonthWithBonus(_timeProvider);
        if (state is not { HasValue: true, Value.IsThrottled: true } || maxEvents <= 0)
            return SmartThrottleResult.NoThrottle;

        long projectCount = (await _projectRepository.GetCountByOrganizationIdAsync(organization.Id)).Total;
        if (projectCount <= 1)
            return SmartThrottleResult.NoThrottle;

        var totals = await GetAcceptedUsageTotalsAsync(utcNow, organization, project);

        // Keep the recorded sampling decision, but report accepted usage at delivery time.
        if (state.Value.FairShareLimit == maxEvents / projectCount)
        {
            return new SmartThrottleResult
            {
                IsThrottled = true,
                SampleRate = state.Value.SampleRate,
                ProjectShare = state.Value.ProjectShare,
                FairShareRatio = state.Value.FairShareRatio,
                FairShareLimit = state.Value.FairShareLimit,
                CurrentProjectUsage = totals.ProjectTotal
            };
        }

        // A changed plan or project count may have removed the need to sample.
        int projectLimit = GetEffectiveProjectLimit(project, maxEvents);
        var allowance = await CalculateEventIngestAllowanceAsync(utcNow, organization, project, maxEvents, projectLimit, totals, 0, false);
        return allowance.SmartThrottle;
    }

    internal Task CompleteSmartThrottleNotificationAsync(string organizationId, string projectId, int usagePeriod)
    {
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        if (GetTotalBucket(utcNow) != usagePeriod)
            return Task.CompletedTask;

        var remaining = utcNow.EndOfMonth() - utcNow + TimeSpan.FromDays(1);
        return _cache.SetAsync(GetSmartThrottleNotificationKey(utcNow, organizationId, projectId), 0, remaining);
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

    private sealed record AcceptedUsageTotals(int OrganizationTotal, int ProjectTotal, int OrganizationCurrentBucket, int ProjectCurrentBucket);
}
