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

    public override async Task ProcessBatchAsync(ICollection<EventContext> contexts)
    {
        // A new stack already counts its first occurrence. Its dates are wrong when that is not the event that created the stack.
        var stacks = contexts.Where(c => !c.IsNew || IsOutsideStackDates(c)).GroupBy(c => c.Event.StackId);
        foreach (var stackGroup in stacks)
            await IncrementEventCountersAsync(stackGroup);
    }

    private static bool IsOutsideStackDates(EventContext ctx)
    {
        return ctx.Stack is not null && (ctx.Event.Date.UtcDateTime < ctx.Stack.FirstOccurrence || ctx.Event.Date.UtcDateTime > ctx.Stack.LastOccurrence);
    }

    private async Task IncrementEventCountersAsync(IGrouping<string, EventContext> stackGroup)
    {
        var stackContexts = stackGroup.ToList();

        try
        {
            int count = stackContexts.Count(c => !c.IsNew);
            var minDate = stackContexts.Min(s => s.Event.Date.UtcDateTime);
            var maxDate = stackContexts.Max(s => s.Event.Date.UtcDateTime);
            if (count > 0)
                await _stackService.IncrementStackUsageAsync(stackContexts[0].Event.OrganizationId, stackContexts[0].Event.ProjectId, stackGroup.Key, minDate, maxDate, count);
            else // Only the dates change. The result is not needed, because false means that the stack already has them.
                await _stackRepository.IncrementEventCounterAsync(stackContexts[0].Event.OrganizationId, stackContexts[0].Event.ProjectId, stackGroup.Key, minDate, maxDate, 0);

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
}
