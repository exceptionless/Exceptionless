using Exceptionless.Core.Pipeline;
using Foundatio.Caching;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Plugins.EventProcessor;

[Priority(5)]
public sealed class CheckForDuplicateReferenceIdPlugin : EventProcessorPluginBase
{
    private const string AddedReferenceIdKey = "AddedReferenceId";
    private readonly ICacheClient _cacheClient;

    public CheckForDuplicateReferenceIdPlugin(ICacheClient cacheClient, AppOptions options, ILoggerFactory loggerFactory) : base(options, loggerFactory)
    {
        _cacheClient = cacheClient;
    }

    public override async Task EventProcessingAsync(EventContext context)
    {
        if (String.IsNullOrEmpty(context.Event.ReferenceId))
            return;

        if (await _cacheClient.AddAsync(GetCacheKey(context.Project.Id, context.Event.ReferenceId), true, TimeSpan.FromDays(1)))
        {
            context.SetProperty(AddedReferenceIdKey, context.Event.ReferenceId);
            return;
        }

        _logger.LogInformation("Discarding event due to duplicate reference id: {ReferenceId}", context.Event.ReferenceId);
        context.IsCancelled = true;
    }

    public override Task EventBatchProcessedAsync(ICollection<EventContext> contexts)
    {
        var values = contexts.Where(c => !String.IsNullOrEmpty(c.Event.ReferenceId) && c.GetProperty(AddedReferenceIdKey) is null).ToDictionary(c => GetCacheKey(c.Project.Id, c.Event.ReferenceId!), v => true);
        if (values.Count == 0)
            return Task.CompletedTask;

        return _cacheClient.SetAllAsync(values, TimeSpan.FromDays(1));
    }

    /// <summary>
    /// Releases the reference ids of events that can be retried, so a retry is not discarded as a duplicate.
    /// </summary>
    public override async Task EventBatchFailedAsync(IReadOnlyCollection<EventContext> unprocessedContexts)
    {
        var cacheKeys = new List<string>();
        // Saved and cancelled events are not retried, so they keep their reference ids.
        foreach (var context in unprocessedContexts.Where(c => c is { IsSaved: false, IsCancelled: false }))
        {
            // Without this property the event is a duplicate, and its reference id belongs to another event.
            if (context.GetProperty(AddedReferenceIdKey) is not string referenceId)
                continue;

            // The pipeline replaces invalid reference ids with a shared value, so retries would be duplicates of each other.
            context.Event.ReferenceId = referenceId;
            cacheKeys.Add(GetCacheKey(context.Project.Id, referenceId));
        }

        if (cacheKeys.Count is 0)
            return;

        try
        {
            await _cacheClient.RemoveAllAsync(cacheKeys);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unable to release reference ids, so retries will be discarded as duplicates: {CacheKeys}: {Message}", cacheKeys, ex.Message);
        }
    }

    private static string GetCacheKey(string projectId, string referenceId)
    {
        return String.Concat("Project:", projectId, ":", referenceId);
    }
}
