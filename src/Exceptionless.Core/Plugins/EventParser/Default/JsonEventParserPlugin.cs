using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Serialization;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Plugins.EventParser;

[Priority(0)]
public class JsonEventParserPlugin : PluginBase, IUtf8EventParserPlugin
{
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly JsonTypeInfo<PersistentEvent> _eventTypeInfo;
    private readonly JsonTypeInfo<List<PersistentEvent>> _eventListTypeInfo;

    public JsonEventParserPlugin(AppOptions options, JsonSerializerOptions jsonOptions, ILoggerFactory loggerFactory) : base(options, loggerFactory)
    {
        // Create lenient parsing options — inbound events from older SDK clients may omit
        // non-nullable properties. We must not reject structurally valid events; the pipeline
        // handles missing/null values gracefully downstream.
        // Build a dedicated resolver so we never mutate the shared DI JsonSerializerOptions resolver,
        // and bind known @-prefixed event data objects directly into strongly-typed models in one pass.
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(EventEnvironmentConverter.ConfigureProperty);
        resolver.Modifiers.Add(EmptyCollectionModifier.SkipEmptyCollections);
        resolver.Modifiers.Add(ClrPropertyNameAliasModifier.AddClrPropertyNameAliases);
        resolver.Modifiers.Add(KnownEventDataModifier.ConfigureEventDataProperties);

        _jsonOptions = new JsonSerializerOptions(jsonOptions)
        {
            RespectNullableAnnotations = false,
            TypeInfoResolver = resolver
        };
        _eventTypeInfo = (JsonTypeInfo<PersistentEvent>)_jsonOptions.GetTypeInfo(typeof(PersistentEvent));
        _eventListTypeInfo = (JsonTypeInfo<List<PersistentEvent>>)_jsonOptions.GetTypeInfo(typeof(List<PersistentEvent>));
    }

    public List<PersistentEvent>? ParseEvents(string input, int apiVersion, string? userAgent)
    {
        if (apiVersion < 2 || String.IsNullOrEmpty(input))
            return null;

        ReadOnlySpan<char> span = input[0] == '\uFEFF' ? input.AsSpan(1) : input.AsSpan();
        switch (input.GetJsonType())
        {
            case JsonType.Object:
            {
                try
                {
                    var ev = JsonSerializer.Deserialize(span, _eventTypeInfo);
                    if (ev is not null)
                        return [ev];
                }
                catch (JsonException ex)
                {
                    // Deserialization failed — the payload is valid JSON but cannot be mapped
                    // to PersistentEvent (e.g. unexpected structure from an unknown SDK version).
                    _logger.LogDebug(ex, "Failed to deserialize event object from input: {Message}", ex.Message);
                }
                break;
            }
            case JsonType.Array:
            {
                try
                {
                    var parsedEvents = JsonSerializer.Deserialize(span, _eventListTypeInfo);
                    return FilterNonNullEvents(parsedEvents);
                }
                catch (JsonException ex)
                {
                    // Deserialization failed — the payload is valid JSON but cannot be mapped
                    // to PersistentEvent[] (e.g. unexpected structure from an unknown SDK version).
                    _logger.LogDebug(ex, "Failed to deserialize event array from input: {Message}", ex.Message);
                }
                break;
            }
        }

        return null;
    }

    public List<PersistentEvent>? ParseEvents(ReadOnlySpan<byte> input, int apiVersion, string? userAgent)
    {
        if (apiVersion < 2 || input.IsEmpty)
            return null;

        if (input.Length >= 3 && input[0] == 0xEF && input[1] == 0xBB && input[2] == 0xBF)
            input = input.Slice(3);

        switch (input.GetJsonType())
        {
            case JsonType.Object:
            {
                try
                {
                    var ev = JsonSerializer.Deserialize(input, _eventTypeInfo);
                    if (ev is not null)
                        return [ev];
                }
                catch (JsonException ex)
                {
                    _logger.LogDebug(ex, "Failed to deserialize event object from UTF-8 input: {Message}", ex.Message);
                }
                break;
            }
            case JsonType.Array:
            {
                try
                {
                    var parsedEvents = JsonSerializer.Deserialize(input, _eventListTypeInfo);
                    return FilterNonNullEvents(parsedEvents);
                }
                catch (JsonException ex)
                {
                    _logger.LogDebug(ex, "Failed to deserialize event array from UTF-8 input: {Message}", ex.Message);
                }
                break;
            }
        }

        return null;
    }

    private static List<PersistentEvent>? FilterNonNullEvents(List<PersistentEvent>? parsedEvents)
    {
        if (parsedEvents is not { Count: > 0 })
            return null;

        for (int i = parsedEvents.Count - 1; i >= 0; i--)
        {
            if (parsedEvents[i] is null)
                parsedEvents.RemoveAt(i);
        }

        return parsedEvents.Count > 0 ? parsedEvents : null;
    }
}
