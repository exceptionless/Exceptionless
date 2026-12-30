namespace Exceptionless.Core.Plugins.EventProcessor;

public interface IEventProcessorPlugin : IPlugin
{
    Task StartupAsync();
    Task EventBatchProcessingAsync(ICollection<EventContext> contexts);
    Task EventBatchProcessedAsync(ICollection<EventContext> contexts);

    /// <summary>
    /// Called after the pipeline ends, even if it throws, with the events that failed or were cancelled. Use it to undo work done by this plugin.
    /// </summary>
    /// <param name="unprocessedContexts">
    /// The events that were not processed. Check <see cref="EventContext.IsSaved"/> and <see cref="EventContext.IsCancelled"/>, because only events that are neither can be retried.
    /// </param>
    Task EventBatchFailedAsync(IReadOnlyCollection<EventContext> unprocessedContexts);
}
