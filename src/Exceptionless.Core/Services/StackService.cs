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
    private const int MaxConcurrentSaves = 10;
    private readonly ILogger<UsageService> _logger;
    private readonly IStackRepository _stackRepository;
    private readonly ICacheClient _cache;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _expireTimeout = TimeSpan.FromHours(12);
    private readonly IResiliencePolicy _pendingStacksPolicy;

    public StackService(IStackRepository stackRepository, ICacheClient cache, TimeProvider timeProvider, ILoggerFactory loggerFactory)
    {
        _stackRepository = stackRepository;
        _cache = cache;
        _timeProvider = timeProvider;
        _logger = loggerFactory.CreateLogger<UsageService>() ?? NullLogger<UsageService>.Instance;
        _pendingStacksPolicy = new ResiliencePolicyBuilder(_logger, timeProvider).WithMaxAttempts(3).WithLinearDelay(TimeSpan.FromMilliseconds(100)).Build();
    }

    public async Task IncrementStackUsageAsync(string organizationId, string projectId, string stackId, DateTime minOccurrenceDateUtc, DateTime maxOccurrenceDateUtc, int count)
    {
        ArgumentException.ThrowIfNullOrEmpty(organizationId);
        ArgumentException.ThrowIfNullOrEmpty(projectId);
        if (count <= 0)
            return;

        await IncrementStackCountersAsync(stackId, minOccurrenceDateUtc, maxOccurrenceDateUtc, count);
        await AddPendingStacksAsync([new StackUsageKey(organizationId, projectId, stackId)]);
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
            _cache.SetIfLowerAsync(GetStackOccurrenceMinDateCacheKey(stackId), minOccurrenceDateUtc, _expireTimeout),
            _cache.SetIfHigherAsync(GetStackOccurrenceMaxDateCacheKey(stackId), maxOccurrenceDateUtc, _expireTimeout)
        );
    }

    /// <summary>
    /// Lists stacks for the next save. Call this after their counters are incremented, because the save takes a stack off the list before it reads the counters.
    /// </summary>
    public async Task AddPendingStacksAsync(IReadOnlyCollection<StackUsageKey> stacks)
    {
        // The stacks are already counted. Listing them again changes nothing, but a caller that fails here would count them again.
        await _pendingStacksPolicy.ExecuteAsync(async _ => await _cache.ListAddAsync(GetStackOccurrenceSetCacheKey(), stacks));
    }

    public async Task SaveStackUsagesAsync(bool sendNotifications = true, CancellationToken cancellationToken = default)
    {
        var stackUsageSet = await _cache.GetListAsync<StackUsageKey>(GetStackOccurrenceSetCacheKey());
        if (!stackUsageSet.HasValue)
            return;

        foreach (var usages in stackUsageSet.Value.Chunk(MaxConcurrentSaves))
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            // Every stack is in this one list and the in-memory cache cannot change a list from several threads, so only the work on each stack's own keys runs concurrently.
            await _cache.ListRemoveAsync(GetStackOccurrenceSetCacheKey(), usages);
            var unsavedUsages = await Task.WhenAll(usages.Select(usage => SaveStackUsageAsync(usage, sendNotifications)));

            foreach (var unsavedUsage in unsavedUsages.OfType<PendingStackUsage>())
                await RestoreStackUsageAsync(unsavedUsage);
        }
    }

    /// <summary>
    /// Moves the pending occurrences of one stack to its document. Returns what must be put back when that fails, and never throws, so that no other stack of the group is affected.
    /// </summary>
    private async Task<PendingStackUsage?> SaveStackUsageAsync(StackUsageKey usage, bool sendNotifications)
    {
        (string organizationId, string projectId, string stackId) = usage;
        var occurrenceMinDate = DateTime.MinValue;
        var occurrenceMaxDate = DateTime.MinValue;
        int takenCount = 0;

        try
        {
            string countCacheKey = GetStackOccurrenceCountCacheKey(stackId);
            var countTask = _cache.GetAsync<long>(countCacheKey, 0);
            string minDateCacheKey = GetStackOccurrenceMinDateCacheKey(stackId);
            var minDateTask = _cache.GetUnixTimeMillisecondsAsync(minDateCacheKey, _timeProvider.GetUtcNow().UtcDateTime);
            string maxDateCacheKey = GetStackOccurrenceMaxDateCacheKey(stackId);
            var maxDateTask = _cache.GetUnixTimeMillisecondsAsync(maxDateCacheKey, _timeProvider.GetUtcNow().UtcDateTime);

            await Task.WhenAll(countTask, minDateTask, maxDateTask);
            occurrenceMinDate = minDateTask.Result;
            occurrenceMaxDate = maxDateTask.Result;

            // A new event is counted before its date is compared. Remove the dates before taking the count, so that an event that found its date already covered is still in the remaining count.
            int occurrenceCount = (int)countTask.Result;
            await Task.WhenAll(
                _cache.RemoveIfEqualAsync(minDateCacheKey, new DateTimeOffset(occurrenceMinDate).ToUnixTimeMilliseconds()),
                _cache.RemoveIfEqualAsync(maxDateCacheKey, new DateTimeOffset(occurrenceMaxDate).ToUnixTimeMilliseconds())
            );
            if (occurrenceCount <= 0)
                return null;

            long remainingCount = await _cache.DecrementAsync(countCacheKey, occurrenceCount, _expireTimeout);
            takenCount = occurrenceCount;
            if (remainingCount > 0)
                await SetOccurrenceDatesAsync(stackId, occurrenceMinDate, occurrenceMaxDate);

            if (!await _stackRepository.IncrementEventCounterAsync(organizationId, projectId, stackId, occurrenceMinDate, occurrenceMaxDate, occurrenceCount, sendNotifications))
                return new PendingStackUsage(usage, occurrenceMinDate, occurrenceMaxDate, takenCount);

            _logger.LogTrace("Increment event count {OccurrenceCount} for organization:{OrganizationId} project:{ProjectId} stack:{StackId} with Min Date:{OccurrenceMinDate} Max Date:{OccurrenceMaxDate}", occurrenceCount, organizationId, projectId, stackId, occurrenceMinDate, occurrenceMaxDate);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error incrementing event count for organization: {OrganizationId} project:{ProjectId} stack:{StackId}: {Message}", organizationId, projectId, stackId, ex.Message);
            return new PendingStackUsage(usage, occurrenceMinDate, occurrenceMaxDate, takenCount);
        }
    }

    private async Task RestoreStackUsageAsync(PendingStackUsage pendingUsage)
    {
        (var usage, var minOccurrenceDateUtc, var maxOccurrenceDateUtc, int count) = pendingUsage;

        try
        {
            if (count > 0)
            {
                await IncrementStackUsageAsync(usage.OrganizationId, usage.ProjectId, usage.StackId, minOccurrenceDateUtc, maxOccurrenceDateUtc, count);
                return;
            }

            // The cache still holds the count, but the dates may have been removed.
            if (minOccurrenceDateUtc > DateTime.MinValue)
                await SetOccurrenceDatesAsync(usage.StackId, minOccurrenceDateUtc, maxOccurrenceDateUtc);

            await _cache.ListAddAsync(GetStackOccurrenceSetCacheKey(), usage);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error restoring event count {OccurrenceCount} for organization: {OrganizationId} project:{ProjectId} stack:{StackId}: {Message}", count, usage.OrganizationId, usage.ProjectId, usage.StackId, ex.Message);
        }
    }

    private Task SetOccurrenceDatesAsync(string stackId, DateTime minOccurrenceDateUtc, DateTime maxOccurrenceDateUtc)
    {
        return Task.WhenAll(
            _cache.SetIfLowerAsync(GetStackOccurrenceMinDateCacheKey(stackId), minOccurrenceDateUtc, _expireTimeout),
            _cache.SetIfHigherAsync(GetStackOccurrenceMaxDateCacheKey(stackId), maxOccurrenceDateUtc, _expireTimeout)
        );
    }

    private sealed record PendingStackUsage(StackUsageKey Usage, DateTime MinOccurrenceDateUtc, DateTime MaxOccurrenceDateUtc, int Count);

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
