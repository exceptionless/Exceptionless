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
        var stacks = contexts.Where(c => !c.IsNew).GroupBy(c => c.Event.StackId).Select(g => g.ToList()).ToList();
        var countedStacks = new List<IReadOnlyList<EventContext>>();

        // Each stack has its own counters and handles its own errors, so there is no need to wait for one before starting the next.
        foreach (var stacksToCount in stacks.Chunk(MaxConcurrentStacks))
        {
            bool[] counted = await Task.WhenAll(stacksToCount.Select(IncrementCountersAsync));
            countedStacks.AddRange(stacksToCount.Where((_, index) => counted[index]));
        }

        // Also list stacks that failed, because their count can be written when their dates are not. The save skips a stack without a count.
        var stackKeys = stacks.Where(s => !String.IsNullOrEmpty(s[0].Event.StackId)).Select(s => new StackUsageKey(s[0].Event.OrganizationId, s[0].Event.ProjectId, s[0].Event.StackId)).ToList();
        if (stackKeys.Count is 0)
            return;

        try
        {
            await _stackService.AddPendingStacksAsync(stackKeys);
        }
        catch (Exception ex)
        {
            SetError(countedStacks.SelectMany(s => s), ex);
            return;
        }

        foreach (var stackContexts in countedStacks)
            UpdateStack(stackContexts);
    }

    private async Task<bool> IncrementCountersAsync(IReadOnlyList<EventContext> stackContexts)
    {
        try
        {
            var minDate = stackContexts.Min(s => s.Event.Date.UtcDateTime);
            var maxDate = stackContexts.Max(s => s.Event.Date.UtcDateTime);
            await _stackService.IncrementStackCountersAsync(stackContexts[0].Event.StackId, minDate, maxDate, stackContexts.Count);
            return true;
        }
        catch (Exception ex)
        {
            SetError(stackContexts, ex);
            return false;
        }
    }

    private static void UpdateStack(IReadOnlyList<EventContext> stackContexts)
    {
        // Contexts with the same stack ID share an instance; update it once for notifications.
        var stack = stackContexts[0].Stack;
        if (stack is null)
            return;

        var minDate = stackContexts.Min(s => s.Event.Date.UtcDateTime);
        if (stack.FirstOccurrence > minDate)
            stack.FirstOccurrence = minDate;

        var maxDate = stackContexts.Max(s => s.Event.Date.UtcDateTime);
        if (stack.LastOccurrence < maxDate)
            stack.LastOccurrence = maxDate;

        stack.TotalOccurrences += stackContexts.Count;
    }

    private void SetError(IEnumerable<EventContext> contexts, Exception ex)
    {
        foreach (var context in contexts)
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
