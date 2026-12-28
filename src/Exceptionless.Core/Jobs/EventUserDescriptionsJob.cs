using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Repositories;
using Foundatio.Jobs;
using Foundatio.Queues;
using Foundatio.Repositories.Exceptions;
using Foundatio.Repositories.Models;
using Foundatio.Resilience;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Jobs;

[Job(Description = "Processes queued event user descriptions.", InitialDelay = "3s")]
public class EventUserDescriptionsJob : QueueJobBase<EventUserDescription>
{
    private readonly IEventRepository _eventRepository;

    public EventUserDescriptionsJob(IQueue<EventUserDescription> queue, IEventRepository eventRepository, TimeProvider timeProvider,
        IResiliencePolicyProvider resiliencePolicyProvider, ILoggerFactory loggerFactory) : base(queue, timeProvider, resiliencePolicyProvider, loggerFactory)
    {
        _eventRepository = eventRepository;
    }

    protected override async Task<JobResult> ProcessQueueEntryAsync(QueueEntryContext<EventUserDescription> context)
    {
        var description = context.QueueEntry.Value;

        _logger.LogTrace("Processing user description: id={0}", context.QueueEntry.Id);

        try
        {
            await ProcessUserDescriptionAsync(description);
            _logger.LogInformation("Processed user description: id={Id}", context.QueueEntry.Id);
        }
        catch (DocumentNotFoundException ex)
        {
            _logger.LogError(ex, "An event with this reference id {ReferenceId} has not been processed yet or was deleted. Queue Id: {Id}", ex.Id, context.QueueEntry.Id);
            return JobResult.FromException(ex);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "An error occurred while processing the EventUserDescription {Id}: {Message}", context.QueueEntry.Id, ex.Message);
            return JobResult.FromException(ex);
        }

        return JobResult.Success;
    }

    private async Task ProcessUserDescriptionAsync(EventUserDescription description)
    {
        var ev = (await _eventRepository.GetByReferenceIdAsync(description.ProjectId, description.ReferenceId)).Documents.FirstOrDefault();
        if (ev is null)
            throw new DocumentNotFoundException(description.ReferenceId);

        var ud = new UserDescription
        {
            EmailAddress = description.EmailAddress,
            Description = description.Description
        };

        // The lookup leaves out the event's search fields, so saving its result would erase them. Patch the stored event instead.
        await _eventRepository.PatchAsync(ev.Id, new ActionPatch<PersistentEvent>(storedEvent =>
        {
            if (description.Data is not null && description.Data.Count > 0)
            {
                // Keep the event's value when a key already exists, such as when the same description is sent or processed twice.
                storedEvent.Data ??= new DataDictionary();
                foreach (var item in description.Data)
                    storedEvent.Data.TryAdd(item.Key, item.Value);
            }

            storedEvent.SetUserDescription(ud);
        }));
    }
}
