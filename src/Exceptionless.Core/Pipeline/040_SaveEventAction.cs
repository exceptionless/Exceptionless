using Exceptionless.Core.Extensions;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Validation;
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
            contexts.ForEach(c => c.IsSaved = true);
        }
        catch (Exception ex)
        {
            // Elasticsearch can save some of the events and reject others. Failing a saved event would store it again when it is retried.
            var savedEventIds = ex is MiniValidatorException ? [] : await GetSavedEventIdsAsync(contexts);
            foreach (var context in contexts)
            {
                context.IsSaved = savedEventIds.Contains(context.Event.Id);
                if (context.IsSaved)
                    continue;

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

    private async Task<HashSet<string>> GetSavedEventIdsAsync(ICollection<EventContext> contexts)
    {
        try
        {
            string[] eventIds = [.. contexts.Select(c => c.Event.Id).Where(id => !String.IsNullOrEmpty(id))];
            var savedEvents = await _eventRepository.GetByIdsAsync(eventIds);
            return savedEvents.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking which events were saved: {Message}", ex.Message);
            return [];
        }
    }

    public override Task ProcessAsync(EventContext ctx)
    {
        return Task.CompletedTask;
    }
}
