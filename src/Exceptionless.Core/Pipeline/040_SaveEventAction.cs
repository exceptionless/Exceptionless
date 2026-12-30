using System.Collections.ObjectModel;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Validation;
using Foundatio.Repositories;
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

    public override async Task ProcessBatchAsync(ICollection<EventContext> contexts)
    {
        try
        {
            await _eventRepository.AddAsync(contexts.Select(c => c.Event).ToList());
            foreach (var context in contexts)
                context.IsSaved = true;
        }
        catch (Exception ex)
        {
            // Some or all events can be saved when this throws, so only fail the ones that are missing. Validation runs before anything is saved.
            var savedEventIds = ex is MiniValidatorException ? ReadOnlySet<string>.Empty : await GetSavedEventIdsAsync(contexts);
            foreach (var context in contexts)
            {
                if (savedEventIds.Contains(context.Event.Id))
                {
                    // The event is stored, so the error came from another event or from work after the save, such as caching or change notifications.
                    // Continue, so the event is still counted on its stack and can send notifications.
                    _logger.LogWarning(ex, "Event {EventId} was saved and will continue, but work after the save, such as change notifications, may not have run: {Message}", context.Event.Id, ex.Message);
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

            foreach (var context in contexts.Where(c => c is { IsNew: true, IsSaved: false }))
                await HandOverFirstOccurrenceAsync(context, contexts);
        }
    }

    /// <summary>
    /// The event that created the stack may never be saved, so report the stack as new with a saved event of the batch.
    /// </summary>
    private async Task HandOverFirstOccurrenceAsync(EventContext failedContext, IEnumerable<EventContext> contexts)
    {
        var next = contexts.FirstOrDefault(c => c is { IsSaved: true, CanBecomeFirstOccurrence: true } && String.Equals(c.Stack!.Id, failedContext.Stack?.Id, StringComparison.Ordinal));
        if (next is null)
            return;

        failedContext.IsNew = false;
        next.IsNew = next.Event.IsFirstOccurrence = true;

        try
        {
            await _eventRepository.MarkAsFirstOccurrenceAsync(next.Event.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unable to mark saved event {EventId} as the first occurrence of stack {StackId}: {Message}", next.Event.Id, next.Stack!.Id, ex.Message);
        }
    }

    private async Task<IReadOnlySet<string>> GetSavedEventIdsAsync(IEnumerable<EventContext> contexts)
    {
        try
        {
            var eventIds = contexts.Select(c => c.Event.Id).Where(id => !String.IsNullOrEmpty(id)).ToArray();
            var savedEvents = await _eventRepository.GetByIdsAsync(eventIds, o => o.Include(e => e.Id));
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
