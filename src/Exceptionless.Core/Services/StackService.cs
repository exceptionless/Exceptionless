using Exceptionless.Core.Repositories;
using Foundatio.Caching;
using Foundatio.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Exceptionless.Core.Services;

/// <summary>
/// Identifies a stack for deferred usage counter updates.
/// </summary>
public record StackUsageKey(string OrganizationId, string ProjectId, string StackId);

public class StackService
{
    private readonly ILogger<UsageService> _logger;
    private readonly IStackRepository _stackRepository;
    private readonly ICacheClient _cache;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _expireTimeout = TimeSpan.FromHours(12);
    private readonly IResiliencePolicy _retryPolicy;

    public StackService(IStackRepository stackRepository, ICacheClient cache, TimeProvider timeProvider, ILoggerFactory loggerFactory)
    {
        _stackRepository = stackRepository;
        _cache = cache;
        _timeProvider = timeProvider;
        _logger = loggerFactory.CreateLogger<UsageService>() ?? NullLogger<UsageService>.Instance;
        _retryPolicy = new ResiliencePolicyBuilder(_logger, timeProvider).WithMaxAttempts(3).WithLinearDelay(TimeSpan.FromMilliseconds(100)).Build();
    }

    public async Task IncrementStackUsageAsync(string organizationId, string projectId, string stackId, DateTime minOccurrenceDateUtc, DateTime maxOccurrenceDateUtc, int count)
    {
        ArgumentException.ThrowIfNullOrEmpty(organizationId);
        ArgumentException.ThrowIfNullOrEmpty(projectId);
        ArgumentException.ThrowIfNullOrEmpty(stackId);
        if (count <= 0)
            return;

        try
        {
            await IncrementStackCountersAsync(stackId, minOccurrenceDateUtc, maxOccurrenceDateUtc, count);
        }
        finally
        {
            // The count can be written when the dates are not.
            await AddPendingStacksAsync([new StackUsageKey(organizationId, projectId, stackId)]);
        }
    }

    /// <summary>
    /// Counts occurrences of a stack. They are saved after the stack is passed to <see cref="AddPendingStacksAsync"/>.
    /// </summary>
    public Task IncrementStackCountersAsync(string stackId, DateTime minOccurrenceDateUtc, DateTime maxOccurrenceDateUtc, int count)
    {
        ArgumentException.ThrowIfNullOrEmpty(stackId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

        return Task.WhenAll(
            _cache.IncrementAsync(GetStackOccurrenceCountCacheKey(stackId), count, _expireTimeout),
            // Writing a date again changes nothing, but the save uses the current time for a date that is missing.
            _retryPolicy.ExecuteAsync(async _ => await _cache.SetIfLowerAsync(GetStackOccurrenceMinDateCacheKey(stackId), minOccurrenceDateUtc, _expireTimeout)).AsTask(),
            _retryPolicy.ExecuteAsync(async _ => await _cache.SetIfHigherAsync(GetStackOccurrenceMaxDateCacheKey(stackId), maxOccurrenceDateUtc, _expireTimeout)).AsTask()
        );
    }

    /// <summary>
    /// Lists stacks for the next save. Call this after their counters are incremented, because the save takes a stack off the list before it reads the counters.
    /// </summary>
    public async Task AddPendingStacksAsync(IReadOnlyCollection<StackUsageKey> stacks)
    {
        ArgumentNullException.ThrowIfNull(stacks);

        // The stacks are already counted. Listing them again changes nothing, but a caller that fails here would count them again.
        await _retryPolicy.ExecuteAsync(async _ => await _cache.ListAddAsync(GetStackOccurrenceSetCacheKey(), stacks));
    }

    public async Task SaveStackUsagesAsync(bool sendNotifications = true, CancellationToken cancellationToken = default)
    {
        string occurrenceSetCacheKey = GetStackOccurrenceSetCacheKey();
        var stackUsageSet = await _cache.GetListAsync<StackUsageKey>(occurrenceSetCacheKey);
        if (!stackUsageSet.HasValue)
            return;

        foreach (var usage in stackUsageSet.Value)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            string organizationId = usage.OrganizationId;
            string projectId = usage.ProjectId;
            string stackId = usage.StackId;

            // Take the stack off the list before its count is read. An event that is counted after the read then lists the stack again.
            await _cache.ListRemoveAsync(occurrenceSetCacheKey, new StackUsageKey(organizationId, projectId, stackId));
            string countCacheKey = GetStackOccurrenceCountCacheKey(stackId);
            var countTask = _cache.GetAsync<long>(countCacheKey, 0);
            string minDateCacheKey = GetStackOccurrenceMinDateCacheKey(stackId);
            var minDateTask = _cache.GetUnixTimeMillisecondsAsync(minDateCacheKey, _timeProvider.GetUtcNow().UtcDateTime);
            string maxDateCacheKey = GetStackOccurrenceMaxDateCacheKey(stackId);
            var maxDateTask = _cache.GetUnixTimeMillisecondsAsync(maxDateCacheKey, _timeProvider.GetUtcNow().UtcDateTime);

            await Task.WhenAll(
                countTask,
                minDateTask,
                maxDateTask
            );

            int occurrenceCount = (int)countTask.Result;
            if (occurrenceCount <= 0)
            {
                await _cache.RemoveAllAsync([minDateCacheKey, maxDateCacheKey]);
                continue;
            }

            await Task.WhenAll(
                _cache.RemoveAllAsync([minDateCacheKey, maxDateCacheKey]),
                _cache.DecrementAsync(countCacheKey, occurrenceCount, _expireTimeout)
            );

            var occurrenceMinDate = minDateTask.Result;
            var occurrenceMaxDate = maxDateTask.Result;
            bool shouldRetry = false;
            try
            {
                if (!await _stackRepository.IncrementEventCounterAsync(organizationId, projectId, stackId, occurrenceMinDate, occurrenceMaxDate, occurrenceCount, sendNotifications))
                {
                    shouldRetry = true;
                    await IncrementStackUsageAsync(organizationId, projectId, stackId, occurrenceMinDate, occurrenceMaxDate, occurrenceCount);
                }
                else
                {
                    _logger.LogTrace("Increment event count {OccurrenceCount} for organization:{OrganizationId} project:{ProjectId} stack:{StackId} with Min Date:{OccurrenceMinDate} Max Date:{OccurrenceMaxDate}", occurrenceCount, organizationId, projectId, stackId, occurrenceMinDate, occurrenceMaxDate);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error incrementing event count for organization: {OrganizationId} project:{ProjectId} stack:{StackId}", organizationId, projectId, stackId);
                if (!shouldRetry)
                {
                    await IncrementStackUsageAsync(organizationId, projectId, stackId, occurrenceMinDate, occurrenceMaxDate, occurrenceCount);
                }
            }
        }
    }

    internal static string GetStackOccurrenceSetCacheKey()
    {
        return "usage:occurrences";
    }

    internal static string GetStackOccurrenceCountCacheKey(string stackId)
    {
        return String.Concat("usage:occurrences:count:", stackId);
    }

    internal static string GetStackOccurrenceMinDateCacheKey(string stackId)
    {
        return String.Concat("usage:occurrences:min:", stackId);
    }

    internal static string GetStackOccurrenceMaxDateCacheKey(string stackId)
    {
        return String.Concat("usage:occurrences:max:", stackId);
    }
}
