using Exceptionless.Core.Models;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Pipeline;

[Priority(60)]
public class UpdateStatsAction : EventPipelineActionBase
{
    private readonly StackService _stackService;
    private readonly IStackRepository _stackRepository;

    public UpdateStatsAction(StackService stackService, IStackRepository stackRepository, AppOptions options, ILoggerFactory loggerFactory) : base(options, loggerFactory)
    {
        _stackService = stackService;
        _stackRepository = stackRepository;
    }

    protected override bool IsCritical => true;

    public override Task ProcessAsync(EventContext ctx)
    {
        return Task.CompletedTask;
    }

    public override Task ProcessBatchAsync(ICollection<EventContext> contexts)
    {
        // A new stack has the date of the event that created it. That date is wrong when another event took over as its first occurrence.
        foreach (var context in contexts.Where(c => c is { IsNew: true, Stack: not null } && (c.Stack.FirstOccurrence != c.Event.Date.UtcDateTime || c.Stack.LastOccurrence != c.Event.Date.UtcDateTime)))
            await UpdateFirstOccurrenceDateAsync(context.Stack!, context.Event.Date.UtcDateTime);

        var stacks = contexts.Where(c => !c.IsNew).GroupBy(c => c.Event.StackId);

        // Each stack has its own counters and handles its own errors, so there is no need to wait for one before starting the next.
        return Task.WhenAll(stacks.Select(IncrementEventCountersAsync));
    }

    private async Task IncrementEventCountersAsync(IGrouping<string, EventContext> stackGroup)
    {
        var stackContexts = stackGroup.ToList();

        try
        {
            int count = stackContexts.Count;
            var minDate = stackContexts.Min(s => s.Event.Date.UtcDateTime);
            var maxDate = stackContexts.Max(s => s.Event.Date.UtcDateTime);
            await _stackService.IncrementStackUsageAsync(stackContexts[0].Event.OrganizationId, stackContexts[0].Event.ProjectId, stackGroup.Key, minDate, maxDate, count);

            // Contexts with the same stack ID share an instance; update it once for notifications.
            var stack = stackContexts[0].Stack;
            if (stack is null)
                return;

            if (stack.FirstOccurrence > minDate)
                stack.FirstOccurrence = minDate;

            if (stack.LastOccurrence < maxDate)
                stack.LastOccurrence = maxDate;

            stack.TotalOccurrences += count;
        }
        catch (Exception ex)
        {
            foreach (var context in stackContexts)
            {
                bool cont = false;
                try
                {
                    cont = HandleError(ex, context);
                }
                catch (Exception handlerException)
                {
                    _logger.LogInformation(handlerException, "Error in HandleError: {Message}", ex.Message);
                }

                if (!cont)
                    context.SetError(ex.Message, ex);
            }
        }
    }

    private async Task UpdateFirstOccurrenceDateAsync(Stack stack, DateTime occurrenceDateUtc)
    {
        try
        {
            await _stackRepository.UpdateFirstOccurrenceDateAsync(stack, occurrenceDateUtc);
        }
        catch (Exception ex)
        {
            // Do not fail the event: it is already saved, so it is not retried, and the stack would never be reported as new.
            _logger.LogError(ex, "Unable to update the first occurrence date of stack {StackId}: {Message}", stack.Id, ex.Message);
        }
    }
}
