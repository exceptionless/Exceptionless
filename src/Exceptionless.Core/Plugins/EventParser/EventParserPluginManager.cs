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

    /// <summary>
    /// Returns the events from the first plugin that can parse the input.
    /// </summary>
    public List<PersistentEvent> ParseEvents(byte[] input, Encoding encoding, int apiVersion, string? userAgent)
    {
        // Decoding keeps a byte order mark, and the parsers would then not recognize the text as JSON. Encodings without a mark have an empty preamble.
        if (encoding.Preamble.Length > 0 && input.AsSpan().StartsWith(encoding.Preamble))
            input = input[encoding.Preamble.Length..];

        // Decoding replaces invalid UTF-8, which the JSON reader would reject.
        if (encoding is not UTF8Encoding || !Utf8.IsValid(input))
            input = Encoding.UTF8.GetBytes(encoding.GetString(input));

        string metricPrefix = "events.parse.";
        foreach (var plugin in Plugins.Values.ToList())
        {
            string metricName = String.Concat(metricPrefix, plugin.Name.ToLower());

            try
            {
                List<PersistentEvent>? events = null;
                AppDiagnostics.Time(() => events = plugin.ParseEvents(input, apiVersion, userAgent), metricName);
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
