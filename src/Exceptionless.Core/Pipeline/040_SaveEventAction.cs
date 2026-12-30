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
            if (savedEventIds.Count > 0)
                _logger.LogWarning(ex, "Error adding events, but {SavedCount} of {EventCount} were saved and will continue. Work after the save, such as change notifications, may not have run: {Message}", savedEventIds.Count, contexts.Count, ex.Message);

            foreach (var context in contexts)
            {
                if (savedEventIds.Contains(context.Event.Id))
                {
                    // The event is stored, so the error came from another event or from work after the save, such as caching or change notifications.
                    // Continue, so the event is still counted on its stack and can send notifications.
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
        }
    }

    private async Task<IReadOnlySet<string>> GetSavedEventIdsAsync(IEnumerable<EventContext> contexts)
    {
        try
        {
            var eventIds = contexts.Select(c => c.Event.Id).Where(id => !String.IsNullOrEmpty(id));
            var savedEvents = await _eventRepository.GetByIdsAsync(new Ids(eventIds), o => o.Include(e => e.Id));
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
