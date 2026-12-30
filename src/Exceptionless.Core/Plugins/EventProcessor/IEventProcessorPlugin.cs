namespace Exceptionless.Core.Plugins.EventProcessor;

public interface IEventProcessorPlugin : IPlugin
{
    Task StartupAsync();
    Task EventBatchProcessingAsync(ICollection<EventContext> contexts);
    Task EventBatchProcessedAsync(ICollection<EventContext> contexts);

    /// <summary>
    /// Called after the pipeline ends, even if it throws, with the events that failed and were not saved. Use it to undo work, because these events can be retried.
    /// </summary>
    /// <remarks>
    /// Cancelled events are not included, because they are not retried. For example, a discarded event keeps its reference id, so sending it again within a day is a duplicate.
    /// </remarks>
    Task EventBatchFailedAsync(ICollection<EventContext> contexts);
}
