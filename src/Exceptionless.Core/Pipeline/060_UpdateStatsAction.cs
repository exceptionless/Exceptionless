using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Services;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Pipeline;

[Priority(60)]
public class UpdateStatsAction : EventPipelineActionBase
{
    private const int MaxConcurrentStacks = 10;
    private readonly StackService _stackService;

    public UpdateStatsAction(StackService stackService, AppOptions options, ILoggerFactory loggerFactory) : base(options, loggerFactory)
    {
        _stackService = stackService;
    }

    protected override bool IsCritical => true;

    public override Task ProcessAsync(EventContext ctx)
    {
        return Task.CompletedTask;
    }

    public override async Task ProcessBatchAsync(ICollection<EventContext> contexts)
    {
        // Each stack has its own counters and handles its own errors, so there is no need to wait for one before starting the next.
        var stacks = contexts.Where(c => !c.IsNew).GroupBy(c => c.Event.StackId);

        // This does not use several threads, because the in-memory cache loses changes to a list that way.
        foreach (var stackGroups in stacks.Chunk(MaxConcurrentStacks))
            await Task.WhenAll(stackGroups.Select(IncrementEventCountersAsync));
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
}
