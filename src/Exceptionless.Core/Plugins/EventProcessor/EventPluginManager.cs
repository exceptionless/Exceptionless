using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Plugins.EventProcessor;

public class EventPluginManager : PluginManagerBase<IEventProcessorPlugin>
{
    private PluginEntry[] _allEntries = [];
    private PluginEntry[] _processingEntries = [];
    private PluginEntry[] _processedEntries = [];

    public EventPluginManager(IServiceProvider serviceProvider, AppOptions options, ILoggerFactory loggerFactory) : base(serviceProvider, options, loggerFactory)
    {
        RebuildEntries();
    }

    protected override void OnPluginsChanged()
    {
        RebuildEntries();
    }

    private void RebuildEntries()
    {
        var all = new List<PluginEntry>(Plugins.Count);
        var processing = new List<PluginEntry>(Plugins.Count);
        var processed = new List<PluginEntry>(Plugins.Count);

        foreach (var plugin in Plugins.Values)
        {
            var entry = new PluginEntry(
                plugin,
                AppDiagnostics.GetOrCreateTimer(String.Concat(_metricPrefix, plugin.Name.ToLowerInvariant())));

            all.Add(entry);

            if (OverridesProcessing(plugin))
                processing.Add(entry);

            if (OverridesProcessed(plugin))
                processed.Add(entry);
        }

        _allEntries = all.ToArray();
        _processingEntries = processing.ToArray();
        _processedEntries = processed.ToArray();
    }

    private static bool OverridesProcessing(IEventProcessorPlugin plugin)
    {
        if (plugin is not EventProcessorPluginBase)
            return true;

        var type = plugin.GetType();
        return type.GetMethod(nameof(EventProcessorPluginBase.EventBatchProcessingAsync))?.DeclaringType != typeof(EventProcessorPluginBase)
            || type.GetMethod(nameof(EventProcessorPluginBase.EventProcessingAsync))?.DeclaringType != typeof(EventProcessorPluginBase);
    }

    private static bool OverridesProcessed(IEventProcessorPlugin plugin)
    {
        if (plugin is not EventProcessorPluginBase)
            return true;

        var type = plugin.GetType();
        return type.GetMethod(nameof(EventProcessorPluginBase.EventBatchProcessedAsync))?.DeclaringType != typeof(EventProcessorPluginBase)
            || type.GetMethod(nameof(EventProcessorPluginBase.EventProcessedAsync))?.DeclaringType != typeof(EventProcessorPluginBase);
    }

    /// <summary>
    /// Runs all the event plugins startup method.
    /// </summary>
    public async Task StartupAsync()
    {
        var entries = _allEntries;
        for (int i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            try
            {
                long startTimestamp = Stopwatch.GetTimestamp();
                try
                {
                    await entry.Plugin.StartupAsync();
                }
                finally
                {
                    entry.Timer.RecordElapsed(startTimestamp);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error calling startup in plugin {PluginName}: {Message}", entry.Plugin.Name, ex.Message);
            }
        }
    }

    /// <summary>
    /// Runs all the event plugins event processing method.
    /// </summary>
    public async Task EventBatchProcessingAsync(ICollection<EventContext> contexts)
    {
        var entries = _processingEntries;
        for (int i = 0; i < entries.Length; i++)
        {
            var contextsToProcess = GetActiveContexts(contexts);
            if (contextsToProcess is null)
                break;

            var entry = entries[i];
            try
            {
                long startTimestamp = Stopwatch.GetTimestamp();
                try
                {
                    await entry.Plugin.EventBatchProcessingAsync(contextsToProcess);
                }
                finally
                {
                    entry.Timer.RecordElapsed(startTimestamp);
                }

                if (!HasActiveContext(contextsToProcess))
                    break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error calling event processing in plugin {PluginName}: {Message}", entry.Plugin.Name, ex.Message);
            }
        }
    }

    /// <summary>
    /// Runs all the event plugins event processed method.
    /// </summary>
    public async Task EventBatchProcessedAsync(ICollection<EventContext> contexts)
    {
        var entries = _processedEntries;
        for (int i = 0; i < entries.Length; i++)
        {
            var contextsToProcess = GetActiveContexts(contexts);
            if (contextsToProcess is null)
                break;

            var entry = entries[i];
            try
            {
                long startTimestamp = Stopwatch.GetTimestamp();
                try
                {
                    await entry.Plugin.EventBatchProcessedAsync(contextsToProcess);
                }
                finally
                {
                    entry.Timer.RecordElapsed(startTimestamp);
                }

                if (!HasActiveContext(contextsToProcess))
                    break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error calling event processed in plugin {PluginName}: {Message}", entry.Plugin.Name, ex.Message);
            }
        }
    }

    private static ICollection<EventContext>? GetActiveContexts(ICollection<EventContext> contexts)
    {
        int totalCount = contexts.Count;
        if (totalCount == 0)
            return null;

        int activeCount = 0;
        foreach (var ctx in contexts)
        {
            if (!ctx.IsCancelled && !ctx.HasError)
                activeCount++;
        }

        if (activeCount == 0)
            return null;

        if (activeCount == totalCount)
            return contexts;

        var active = new List<EventContext>(activeCount);
        foreach (var ctx in contexts)
        {
            if (!ctx.IsCancelled && !ctx.HasError)
                active.Add(ctx);
        }

        return active;
    }

    private static bool HasActiveContext(ICollection<EventContext> contexts)
    {
        foreach (var ctx in contexts)
        {
            if (!ctx.IsCancelled && !ctx.HasError)
                return true;
        }

        return false;
    }

    private readonly record struct PluginEntry(IEventProcessorPlugin Plugin, Histogram<double> Timer);
}
