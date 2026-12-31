using Exceptionless.Core.Models;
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
        if (!ShouldCheckForDuplicate(context))
            return;

        if (await _cacheClient.AddAsync(GetCacheKey(context.Project, context.Event.ReferenceId), true, TimeSpan.FromDays(1)))
        {
            context.SetProperty(AddedReferenceIdKey, context.Event.ReferenceId);
            return;
        }

        _logger.LogInformation("Discarding event due to duplicate reference id: {ReferenceId}", context.Event.ReferenceId);
        context.IsCancelled = true;
    }

    public override Task EventBatchProcessedAsync(ICollection<EventContext> contexts)
    {
        var values = contexts.Where(c => ShouldCheckForDuplicate(c) && !c.HasProperty(AddedReferenceIdKey)).ToDictionary(c => GetCacheKey(c.Project, c.Event.ReferenceId), v => true);
        if (values.Count == 0)
            return Task.CompletedTask;

        return _cacheClient.SetAllAsync(values, TimeSpan.FromDays(1));
    }

    /// <summary>
    /// Releases the reference ids of events that can be retried, so a retry is not discarded as a duplicate.
    /// </summary>
    public override async Task EventBatchFailedAsync(IReadOnlyCollection<EventContext> failedContexts)
    {
        var cacheKeys = new List<string>(failedContexts.Count);
        // Saved and cancelled events are not retried, so they keep their reference ids.
        foreach (var context in failedContexts.Where(c => c is { IsSaved: false, IsCancelled: false }))
        {
            // Without this property the event is a duplicate, and its reference id belongs to another event.
            if (context.GetProperty(AddedReferenceIdKey) is not string referenceId)
                continue;

            // The pipeline can replace the reference id of the event, so release the one that was added.
            cacheKeys.Add(GetCacheKey(context.Project, referenceId));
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

    /// <summary>
    /// Decides whether the reference id identifies the event, so it can be cached and checked for duplicates.
    /// </summary>
    /// <remarks>
    /// The pipeline replaces an invalid id with <see cref="TruncateFieldsAction.InvalidReferenceId"/> after this check, so an invalid
    /// id never identifies a saved event. The replacement is a valid identifier, but many events share it. A retried event can already
    /// have it.
    /// </remarks>
    private static bool ShouldCheckForDuplicate(EventContext context)
    {
        string? referenceId = context.Event.ReferenceId;
        if (String.IsNullOrEmpty(referenceId) || !context.Event.HasValidReferenceId())
            return false;

        return !String.Equals(referenceId, TruncateFieldsAction.InvalidReferenceId, StringComparison.Ordinal);
    }

    private static string GetCacheKey(Project project, string? referenceId)
    {
        return String.Concat("Project:", project.Id, ":", referenceId);
    }
}
