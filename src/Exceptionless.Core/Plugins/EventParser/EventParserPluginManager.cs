using System.Text;
using System.Text.Unicode;
using Exceptionless.Core.Models;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Plugins.EventParser;

public class EventParserPluginManager : PluginManagerBase<IEventParserPlugin>
{
    private readonly TimeProvider _timeProvider;

    public EventParserPluginManager(IServiceProvider serviceProvider, AppOptions options,
        TimeProvider timeProvider, ILoggerFactory loggerFactory) : base(serviceProvider, options, loggerFactory)
    {
        _timeProvider = timeProvider;
    }

    public List<PersistentEvent> ParseEvents(string input, int apiVersion, string? userAgent)
    {
        return ParseEvents(Encoding.UTF8.GetBytes(input), Encoding.UTF8, apiVersion, userAgent);
    }

    /// <summary>
    /// Returns the events from the first plugin that can parse the input. The input is only decoded to a string for plugins that need one.
    /// </summary>
    public List<PersistentEvent> ParseEvents(byte[] input, Encoding encoding, int apiVersion, string? userAgent)
    {
        // Decoding replaces invalid bytes, but the JSON reader rejects them. Decode those posts so they are still accepted.
        bool isValidUtf8 = encoding is UTF8Encoding && Utf8.IsValid(input);
        string? decodedInput = null;

        string metricPrefix = "events.parse.";
        foreach (var plugin in Plugins.Values.ToList())
        {
            string metricName = String.Concat(metricPrefix, plugin.Name.ToLower());

            try
            {
                List<PersistentEvent>? events = null;
                AppDiagnostics.Time(() => events = isValidUtf8 && plugin is IUtf8EventParserPlugin utf8Plugin
                    ? utf8Plugin.ParseEvents(input, apiVersion, userAgent)
                    : plugin.ParseEvents(decodedInput ??= encoding.GetString(input), apiVersion, userAgent), metricName);
                if (events is null)
                    continue;

                // Set required event properties
                events.ForEach(e =>
                {
                    if (e.Date == DateTimeOffset.MinValue)
                        e.Date = _timeProvider.GetLocalNow();

                    if (String.IsNullOrWhiteSpace(e.Type))
                        e.Type = e.HasError() || e.HasSimpleError() ? Event.KnownTypes.Error : Event.KnownTypes.Log;
                });

                return events;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error calling ParseEvents in plugin {PluginName}: {Message}", plugin.Name, ex.Message);
            }
        }

        return new List<PersistentEvent>();
    }
}
