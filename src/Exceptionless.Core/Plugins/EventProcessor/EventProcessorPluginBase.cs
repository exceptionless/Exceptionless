using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Plugins.EventProcessor;

public abstract class EventProcessorPluginBase : PluginBase, IEventProcessorPlugin
{
    public EventProcessorPluginBase(AppOptions options, ILoggerFactory loggerFactory) : base(options, loggerFactory) { }

    protected bool ContinueOnError { get; set; }

    public virtual Task StartupAsync()
    {
        return Task.CompletedTask;
    }

    public virtual async Task EventBatchProcessingAsync(ICollection<EventContext> contexts)
    {
        foreach (var ctx in contexts)
        {
            try
            {
                await EventProcessingAsync(ctx);
            }
            catch (Exception ex)
            {
                bool cont = false;
                try
                {
                    cont = HandleError(ex, ctx);
                }
                catch { }

                if (!cont)
                    ctx.SetError(ex.Message, ex);
            }
        }
    }

    public virtual Task EventProcessingAsync(EventContext context)
    {
        return Task.CompletedTask;
    }

    public virtual async Task EventBatchProcessedAsync(ICollection<EventContext> contexts)
    {
        foreach (var ctx in contexts)
        {
            try
            {
                await EventProcessedAsync(ctx);
            }
            catch (Exception ex)
            {
                bool cont = false;
                try
                {
                    cont = HandleError(ex, ctx);
                }
                catch { }

                if (!cont)
                    ctx.SetError(ex.Message, ex);
            }
        }
    }

    public virtual Task EventProcessedAsync(EventContext context)
    {
        return Task.CompletedTask;
    }

    public virtual async Task EventBatchFailedAsync(IReadOnlyCollection<EventContext> unprocessedContexts)
    {
        foreach (var ctx in unprocessedContexts)
        {
            try
            {
                await EventFailedAsync(ctx);
            }
            catch (Exception ex)
            {
                // Keep the original error on the context, because it decides whether the event is retried.
                _logger.LogError(ex, "Error calling event failed in plugin {PluginName}: {Message}", Name, ex.Message);
            }
        }
    }

    public virtual Task EventFailedAsync(EventContext context)
    {
        return Task.CompletedTask;
    }

    public virtual bool HandleError(Exception exception, EventContext context)
    {
        return ContinueOnError;
    }
}
