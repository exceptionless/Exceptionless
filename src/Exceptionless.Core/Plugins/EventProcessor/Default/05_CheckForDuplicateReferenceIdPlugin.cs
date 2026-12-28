using Exceptionless.Core.Pipeline;
using Foundatio.Caching;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Plugins.EventProcessor;

[Priority(5)]
public sealed class CheckForDuplicateReferenceIdPlugin : EventProcessorPluginBase
{
    private readonly ICacheClient _cacheClient;

    public CheckForDuplicateReferenceIdPlugin(ICacheClient cacheClient, AppOptions options, ILoggerFactory loggerFactory) : base(options, loggerFactory)
    {
        _cacheClient = cacheClient;
    }

    public override async Task EventProcessingAsync(EventContext context)
    {
        if (String.IsNullOrEmpty(context.Event.ReferenceId))
            return;

        if (await _cacheClient.AddAsync(GetCacheKey(context), true, TimeSpan.FromDays(1)))
        {
            context.SetProperty("AddedReferenceId", true);
            return;
        }

        _logger.LogInformation("Discarding event due to duplicate reference id: {ReferenceId}", context.Event.ReferenceId);
        context.IsCancelled = true;
    }

    public override Task EventBatchProcessedAsync(ICollection<EventContext> contexts)
    {
        var values = contexts.Where(c => !String.IsNullOrEmpty(c.Event.ReferenceId) && c.GetProperty("AddedReferenceId") is null).ToDictionary(GetCacheKey, v => true);
        if (values.Count == 0)
            return Task.CompletedTask;

        return _cacheClient.SetAllAsync(values, TimeSpan.FromDays(1));
    }

    /// <summary>
    /// Forgets the reference ids of events that were not saved. Otherwise their retry is discarded as a duplicate.
    /// </summary>
    public Task ReleaseReferenceIdsAsync(IEnumerable<EventContext> contexts)
    {
        string[] cacheKeys = [.. contexts.Where(c => !c.IsSaved && c.GetProperty("AddedReferenceId") is not null).Select(GetCacheKey)];
        return cacheKeys.Length > 0 ? _cacheClient.RemoveAllAsync(cacheKeys) : Task.CompletedTask;
    }

    private static string GetCacheKey(EventContext context)
    {
        return String.Concat("Project:", context.Project.Id, ":", context.Event.ReferenceId);
    }
}
