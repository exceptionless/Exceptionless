using System.Collections.ObjectModel;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Validation;
using Foundatio.Repositories;
using Foundatio.Repositories.Models;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Pipeline;

[Priority(40)]
public class SaveEventAction : EventPipelineActionBase
{
    private readonly IEventRepository _eventRepository;

    public SaveEventAction(IEventRepository eventRepository, AppOptions options, ILoggerFactory loggerFactory) : base(options, loggerFactory)
    {
        _eventRepository = eventRepository;
    }

    protected override bool IsCritical => true;

    public override Task ProcessBatchAsync(ICollection<EventContext> contexts)
    {
        return SaveAsync(contexts, contexts);
    }

    private async Task SaveAsync(ICollection<EventContext> contexts, ICollection<EventContext> batch)
    {
        try
        {
            await _eventRepository.AddAsync(contexts.Select(c => c.Event).ToList());
            foreach (var context in contexts)
                context.IsSaved = true;
        }
        catch (MiniValidatorException) when (contexts.Count > 1)
        {
            // One invalid event stops the whole batch from being saved. Save each half separately until only invalid events are left.
            foreach (var half in contexts.Chunk((contexts.Count + 1) / 2))
                await SaveAsync(half, batch);
        }
        catch (Exception ex)
        {
            // Some or all events can be saved when this throws, so only fail the ones that are missing.
            var savedEventIds = await GetSavedEventIdsAsync(contexts);
            if (savedEventIds.Count > 0)
                _logger.LogError(ex, "Error adding events, but {SavedCount} of {EventCount} were saved: {Message}", savedEventIds.Count, contexts.Count, ex.Message);

            foreach (var context in contexts)
            {
                if (savedEventIds.Contains(context.Event.Id))
                {
                    context.IsSaved = true;
                    continue;
                }

                bool cont = false;
                try
                {
                    cont = HandleError(ex, context);
                }
                catch { }

                if (!cont)
                    context.SetError(ex.Message, ex);
            }

            foreach (var context in contexts.Where(c => c is { IsNew: true, HasError: true }))
                await HandOverFirstOccurrenceAsync(context, batch);
        }
    }

    /// <summary>
    /// The event that created the stack may never be saved, so report the stack as new with another event of the batch.
    /// </summary>
    private async Task HandOverFirstOccurrenceAsync(EventContext failedContext, ICollection<EventContext> batch)
    {
        var next = batch.FirstOrDefault(c => c.CanBecomeFirstOccurrence && String.Equals(c.Stack!.Id, failedContext.Stack?.Id, StringComparison.Ordinal));
        if (next is null)
            return;

        failedContext.IsNew = false;
        next.IsNew = next.Event.IsFirstOccurrence = true;
        if (!next.IsSaved)
            return;

        try
        {
            // A patch would copy the root error field, which Elasticsearch adds for searches, into the data of the event.
            await _eventRepository.SaveAsync(next.Event);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unable to mark saved event {EventId} as the first occurrence of stack {StackId}: {Message}", next.Event.Id, next.Stack!.Id, ex.Message);
        }
    }

    private async Task<IReadOnlySet<string>> GetSavedEventIdsAsync(ICollection<EventContext> contexts)
    {
        try
        {
            var ids = contexts.Select(c => c.Event.Id).Where(id => !String.IsNullOrEmpty(id)).ToArray();
            var savedEvents = await _eventRepository.GetByIdsAsync(ids, o => o.Include(e => e.Id));
            return savedEvents.Select(e => e.Id).ToHashSet();
        }
        catch (Exception ex)
        {
            // Retrying a saved event duplicates it, but not retrying a missing one loses it.
            _logger.LogError(ex, "Unable to check which events were saved, so all of them will be retried: {Message}", ex.Message);
            return ReadOnlySet<string>.Empty;
        }
    }

    public override Task ProcessAsync(EventContext ctx)
    {
        return Task.CompletedTask;
    }
}
