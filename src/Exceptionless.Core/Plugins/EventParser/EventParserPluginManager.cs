using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text;
using Exceptionless.Core.Models;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Plugins.EventParser;

public class EventParserPluginManager : PluginManagerBase<IEventParserPlugin>
{
    private const string MetricPrefix = "events.parse.";
    private readonly TimeProvider _timeProvider;
    private PluginEntry[] _entries = [];

    public EventParserPluginManager(IServiceProvider serviceProvider, AppOptions options,
        TimeProvider timeProvider, ILoggerFactory loggerFactory) : base(serviceProvider, options, loggerFactory)
    {
        _timeProvider = timeProvider;
        RebuildEntries();
    }

    protected override void OnPluginsChanged()
    {
        RebuildEntries();
    }

    private void RebuildEntries()
    {
        var entries = new PluginEntry[Plugins.Count];
        int index = 0;
        foreach (var plugin in Plugins.Values)
        {
            entries[index++] = new PluginEntry(
                plugin,
                plugin as IUtf8EventParserPlugin,
                AppDiagnostics.GetOrCreateTimer(String.Concat(MetricPrefix, plugin.Name.ToLowerInvariant())));
        }

        _entries = entries;
    }

    /// <summary>
    /// Runs through the event parser plugins to parse the input string into events.
    /// </summary>
    public List<PersistentEvent> ParseEvents(string input, int apiVersion, string? userAgent)
    {
        var entries = _entries;
        for (int i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            try
            {
                List<PersistentEvent>? events;
                long startTimestamp = Stopwatch.GetTimestamp();
                try
                {
                    events = entry.Plugin.ParseEvents(input, apiVersion, userAgent);
                }
                finally
                {
                    entry.Timer.RecordElapsed(startTimestamp);
                }

                if (events is null)
                    continue;

                NormalizeParsedEvents(events);
                return events;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error calling ParseEvents in plugin {PluginName}: {Message}", entry.Plugin.Name, ex.Message);
            }
        }

        return [];
    }

    /// <summary>
    /// Runs through the event parser plugins using UTF-8 bytes directly when supported, avoiding intermediate UTF-16 string allocation.
    /// </summary>
    public List<PersistentEvent> ParseEvents(ReadOnlySpan<byte> utf8Input, int apiVersion, string? userAgent)
    {
        string? decodedInput = null;
        var entries = _entries;
        for (int i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            try
            {
                List<PersistentEvent>? events;
                long startTimestamp = Stopwatch.GetTimestamp();
                try
                {
                    if (entry.Utf8Plugin is not null)
                    {
                        events = entry.Utf8Plugin.ParseEvents(utf8Input, apiVersion, userAgent);
                    }
                    else
                    {
                        decodedInput ??= DecodeUtf8(utf8Input);
                        events = entry.Plugin.ParseEvents(decodedInput, apiVersion, userAgent);
                    }
                }
                finally
                {
                    entry.Timer.RecordElapsed(startTimestamp);
                }

                if (events is null)
                    continue;

                NormalizeParsedEvents(events);
                return events;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error calling ParseEvents in plugin {PluginName}: {Message}", entry.Plugin.Name, ex.Message);
            }
        }

        return [];
    }

    private void NormalizeParsedEvents(List<PersistentEvent> events)
    {
        // Set required event properties
        DateTimeOffset? localNow = null;
        for (int i = 0; i < events.Count; i++)
        {
            var ev = events[i];
            if (ev.Date == DateTimeOffset.MinValue)
                ev.Date = localNow ??= _timeProvider.GetLocalNow();

            if (String.IsNullOrWhiteSpace(ev.Type))
                ev.Type = ev.HasError() || ev.HasSimpleError() ? Event.KnownTypes.Error : Event.KnownTypes.Log;
        }
    }

    private static string DecodeUtf8(ReadOnlySpan<byte> utf8Input)
    {
        if (utf8Input.Length >= 3 && utf8Input[0] == 0xEF && utf8Input[1] == 0xBB && utf8Input[2] == 0xBF)
            utf8Input = utf8Input.Slice(3);

        return Encoding.UTF8.GetString(utf8Input);
    }

    private readonly record struct PluginEntry(
        IEventParserPlugin Plugin,
        IUtf8EventParserPlugin? Utf8Plugin,
        Histogram<double> Timer);
}
