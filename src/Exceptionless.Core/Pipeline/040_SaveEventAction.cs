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
    private readonly MiniValidationValidator _validator;

    public SaveEventAction(IEventRepository eventRepository, MiniValidationValidator validator, AppOptions options, ILoggerFactory loggerFactory) : base(options, loggerFactory)
    {
        _eventRepository = eventRepository;
        _validator = validator;
    }

    protected override bool IsCritical => true;

    public override async Task ProcessBatchAsync(ICollection<EventContext> contexts)
    {
        // The repository rejects the whole batch when one event is invalid, so only pass it the valid events.
        var validContexts = new List<EventContext>(contexts.Count);
        foreach (var context in contexts)
        {
            try
            {
                await _validator.ValidateAndThrowAsync(context.Event);
                validContexts.Add(context);
            }
            catch (Exception ex)
            {
                SetContextError(ex, context);
            }
        }

        if (validContexts.Count == 0)
            return;

        try
        {
            await _eventRepository.AddAsync(validContexts.Select(c => c.Event).ToList(), o => o.SkipValidation());
        }
        catch (Exception ex)
        {
            foreach (var context in validContexts)
                SetContextError(ex, context);
        }
    }

    private void SetContextError(Exception exception, EventContext context)
    {
        bool shouldContinue = false;
        try
        {
            shouldContinue = HandleError(exception, context);
        }
        catch { }

        if (!shouldContinue)
            context.SetError(exception.Message, exception);
    }

    public override Task ProcessAsync(EventContext ctx)
    {
        return Task.CompletedTask;
    }
}
