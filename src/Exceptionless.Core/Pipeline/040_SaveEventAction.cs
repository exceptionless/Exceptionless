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
        catch (MiniValidatorException) when (contexts.Count > 1)
        {
            // One invalid event stops the whole batch from being saved. Save each half separately until only invalid events are left.
            foreach (var half in contexts.Chunk((contexts.Count + 1) / 2))
                await ProcessBatchAsync(half);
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
