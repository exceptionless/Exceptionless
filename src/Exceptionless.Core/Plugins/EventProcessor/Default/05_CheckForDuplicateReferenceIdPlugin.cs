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

    public override Task EventBatchProcessingAsync(ICollection<EventContext> contexts)
    {
        HashSet<string>? seenCacheKeys = null;
        List<(EventContext Context, string CacheKey)>? uniqueContexts = null;

        foreach (var context in contexts)
        {
            if (String.IsNullOrEmpty(context.Event.ReferenceId))
                continue;

            string cacheKey = GetCacheKey(context);
            seenCacheKeys ??= new HashSet<string>(StringComparer.Ordinal);
            if (!seenCacheKeys.Add(cacheKey))
            {
                _logger.LogInformation("Discarding event due to duplicate reference id: {ReferenceId}", context.Event.ReferenceId);
                context.IsCancelled = true;
                continue;
            }

            uniqueContexts ??= new List<(EventContext Context, string CacheKey)>();
            uniqueContexts.Add((context, cacheKey));
        }

        if (uniqueContexts is null)
            return Task.CompletedTask;

        if (uniqueContexts.Count == 1)
            return CheckReferenceIdAsync(uniqueContexts[0].Context, uniqueContexts[0].CacheKey);

        var tasks = new Task[uniqueContexts.Count];
        for (int i = 0; i < uniqueContexts.Count; i++)
            tasks[i] = CheckReferenceIdAsync(uniqueContexts[i].Context, uniqueContexts[i].CacheKey);

        return Task.WhenAll(tasks);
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

    private async Task CheckReferenceIdAsync(EventContext context, string cacheKey)
    {
        try
        {
            if (await _cacheClient.AddAsync(cacheKey, true, TimeSpan.FromDays(1)))
            {
                context.SetProperty("AddedReferenceId", true);
                return;
            }

            _logger.LogInformation("Discarding event due to duplicate reference id: {ReferenceId}", context.Event.ReferenceId);
            context.IsCancelled = true;
        }
        catch (Exception ex)
        {
            bool cont = false;
            try
            {
                cont = HandleError(ex, context);
            }
            catch { }

            if (!cont)
                context.SetError(ex.Message, ex);
        }
    }

    public override Task EventBatchProcessedAsync(ICollection<EventContext> contexts)
    {
        Dictionary<string, bool>? values = null;
        foreach (var context in contexts)
        {
            if (String.IsNullOrEmpty(context.Event.ReferenceId) || context.GetProperty("AddedReferenceId") is not null)
                continue;

            values ??= new Dictionary<string, bool>();
            values[GetCacheKey(context)] = true;
        }

        if (values is null)
            return Task.CompletedTask;

        return _cacheClient.SetAllAsync(values, TimeSpan.FromDays(1));
    }

    private static string GetCacheKey(EventContext context)
    {
        return String.Concat("Project:", context.Project.Id, ":", context.Event.ReferenceId);
    }
}
