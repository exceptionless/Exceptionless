using System.Buffers;
using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Exceptionless.Core.Models;
using Exceptionless.Core.Serialization;
using Foundatio.Serializer;

namespace Exceptionless.Core.Extensions;

public static class DataDictionaryExtensions
{
    /// <summary>
    /// Retrieves a typed value from the <see cref="DataDictionary"/>, deserializing if necessary.
    /// </summary>
    public static T? GetValue<T>(this DataDictionary extendedData, string key, JsonSerializerOptions options)
    {
        if (!extendedData.TryGetValue(key, out object? data))
            throw new KeyNotFoundException($"Key \"{key}\" not found in the dictionary.");

        if (data is T value)
            return value;

        if (data is JsonDocument jsonDocument)
            data = jsonDocument.RootElement;

        if (data is JsonElement jsonElement)
        {
            try
            {
                if (typeof(T) == typeof(string))
                    return (T?)(object?)GetJsonElementString(jsonElement);

                return jsonElement.Deserialize<T>(options);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
            {
                // Ignored - fall through to next handler.
            }
        }

        if (data is JsonNode jsonNode)
        {
            try
            {
                return jsonNode.Deserialize<T>(options);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
            {
                // Ignored - fall through to next handler.
            }
        }

        if (data is Dictionary<string, object?> or List<object?>)
        {
            try
            {
                object? normalizedValue = NormalizeValueForType(data, typeof(T));
                return DeserializeViaUtf8Buffer<T>(normalizedValue, options);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
            {
                // Ignored - fall through to next handler.
            }
        }

        if (data is string json && json.IsJson())
        {
            try
            {
                return JsonSerializer.Deserialize<T>(json, options);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or ArgumentException)
            {
                // Ignored - fall through to direct type conversion.
            }
        }

        return ConvertFallback<T>(data);
    }

    /// <summary>
    /// Retrieves a typed value from the <see cref="DataDictionary"/>, deserializing if necessary.
    /// </summary>
    public static T? GetValue<T>(this DataDictionary extendedData, string key, ITextSerializer serializer)
    {
        if (!extendedData.TryGetValue(key, out object? data))
            throw new KeyNotFoundException($"Key \"{key}\" not found in the dictionary.");

        if (data is T value)
            return value;

        // JsonDocument -> JsonElement
        if (data is JsonDocument jsonDocument)
            data = jsonDocument.RootElement;

        if (data is JsonElement jsonElement)
        {
            try
            {
                if (typeof(T) == typeof(string))
                    return (T?)(object?)GetJsonElementString(jsonElement);

                string elementJson = jsonElement.GetRawText();
                return serializer.Deserialize<T>(elementJson);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
            {
                // Ignored - fall through to next handler.
            }
        }

        // JsonNode (JsonObject/JsonArray/JsonValue)
        if (data is JsonNode jsonNode)
        {
            try
            {
                string jsonString = jsonNode.ToJsonString();
                return serializer.Deserialize<T>(jsonString);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
            {
                // Ignored - fall through to next handler.
            }
        }

        if (data is Dictionary<string, object?> or List<object?>)
        {
            try
            {
                object? normalizedValue = NormalizeValueForType(data, typeof(T));
                if (normalizedValue is not null)
                {
                    using var stream = new MemoryStream();
                    serializer.Serialize(normalizedValue, stream);
                    stream.Position = 0;
                    return (T?)serializer.Deserialize(stream, typeof(T));
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
            {
                // Ignored - fall through to next handler.
            }
        }

        // JSON string
        if (data is string json && json.IsJson())
        {
            try
            {
                return serializer.Deserialize<T>(json);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or ArgumentException)
            {
                // Ignored - fall through to direct type conversion.
            }
        }

        return ConvertFallback<T>(data);
    }

    private static string? GetJsonElementString(JsonElement jsonElement)
    {
        return jsonElement.ValueKind switch
        {
            JsonValueKind.String => jsonElement.GetString(),
            JsonValueKind.Number => jsonElement.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null => null,
            _ => jsonElement.GetRawText()
        };
    }

    private static T? DeserializeViaUtf8Buffer<T>(object? value, JsonSerializerOptions options)
    {
        if (value is null)
            return default;

        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
            JsonSerializer.Serialize(writer, value, value.GetType(), options);

        return JsonSerializer.Deserialize<T>(buffer.WrittenSpan, options);
    }

    private static T? ConvertFallback<T>(object? data)
    {
        // Fallback: attempt direct type conversion
        try
        {
            if (data is not null)
                return data.ToType<T>();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or InvalidCastException or ArgumentException)
        {
            // Ignored - preserve legacy GetValue<T> behavior: failed conversion returns default.
        }

        return default;
    }

    private sealed record JsonPropertyBinding(string JsonName, Type PropertyType);

    private static readonly ConcurrentDictionary<Type, Dictionary<string, JsonPropertyBinding>> _propertyMaps = new();
    private static readonly ConcurrentDictionary<Type, bool> _preserveDictionaryKeysCache = new();
    private static readonly ConcurrentDictionary<Type, Type?> _enumerableElementTypeCache = new();
    private static readonly JsonSerializerOptions _propertyNameOptions = new JsonSerializerOptions().ConfigureExceptionlessDefaults();

    private static object? NormalizeValueForType(object? value, Type targetType)
    {
        if (value is null)
            return null;

        targetType = Nullable.GetUnderlyingType(targetType) ?? targetType;

        if (value is Dictionary<string, object?> dictionary)
            return NormalizeDictionaryForType(dictionary, targetType);

        if (value is List<object?> list)
        {
            Type? elementType = GetEnumerableElementType(targetType);
            if (elementType is null || elementType == typeof(object))
                return list;

            List<object?>? normalized = null;
            for (int i = 0; i < list.Count; i++)
            {
                object? item = list[i];
                object? normalizedItem = NormalizeValueForType(item, elementType);
                if (normalized is null)
                {
                    if (ReferenceEquals(item, normalizedItem))
                        continue;

                    normalized = new List<object?>(list.Count);
                    for (int j = 0; j < i; j++)
                        normalized.Add(list[j]);
                }

                normalized.Add(normalizedItem);
            }

            return normalized ?? list;
        }

        return value;
    }

    private static object NormalizeDictionaryForType(Dictionary<string, object?> dictionary, Type targetType)
    {
        if (dictionary.Count == 0 || ShouldPreserveDictionaryKeys(targetType))
            return dictionary;

        Dictionary<string, JsonPropertyBinding> propertyMap = _propertyMaps.GetOrAdd(targetType, CreatePropertyMap);
        if (propertyMap.Count == 0)
            return dictionary;

        // Fast path: check if all keys already use canonical JSON names and no child needs rewriting.
        bool needsRewrite = false;
        foreach ((string key, object? value) in dictionary)
        {
            if (!propertyMap.TryGetValue(key, out JsonPropertyBinding? property))
                continue;

            if (!String.Equals(key, property.JsonName, StringComparison.OrdinalIgnoreCase))
            {
                needsRewrite = true;
                break;
            }

            if (value is Dictionary<string, object?> or List<object?>)
            {
                object? normalizedChild = NormalizeValueForType(value, property.PropertyType);
                if (!ReferenceEquals(value, normalizedChild))
                {
                    needsRewrite = true;
                    break;
                }
            }
        }

        if (!needsRewrite)
            return dictionary;

        var normalized = new Dictionary<string, object?>(dictionary.Count, StringComparer.OrdinalIgnoreCase);
        var currentFormatKeys = new Dictionary<string, bool>(dictionary.Count, StringComparer.OrdinalIgnoreCase);

        foreach ((string key, object? value) in dictionary)
        {
            if (!propertyMap.TryGetValue(key, out JsonPropertyBinding? property))
            {
                normalized[key] = value;
                continue;
            }

            object? normalizedValue = NormalizeValueForType(value, property.PropertyType);
            bool isCurrentFormatKey = String.Equals(key, property.JsonName, StringComparison.OrdinalIgnoreCase);

            if (normalized.ContainsKey(property.JsonName) && currentFormatKeys.TryGetValue(property.JsonName, out bool existingIsCurrentFormatKey) && existingIsCurrentFormatKey && !isCurrentFormatKey)
                continue;

            normalized[property.JsonName] = normalizedValue;
            currentFormatKeys[property.JsonName] = isCurrentFormatKey;
        }

        return normalized;
    }

    private static Dictionary<string, JsonPropertyBinding> CreatePropertyMap(Type targetType)
    {
        var map = new Dictionary<string, JsonPropertyBinding>(StringComparer.OrdinalIgnoreCase);
        JsonTypeInfo typeInfo = _propertyNameOptions.GetTypeInfo(targetType);

        foreach (JsonPropertyInfo jsonProperty in typeInfo.Properties)
        {
            if (jsonProperty.AttributeProvider is not PropertyInfo property)
                continue;

            if (property.GetIndexParameters().Length > 0)
                continue;

            string jsonName = jsonProperty.Name;
            var binding = new JsonPropertyBinding(jsonName, property.PropertyType);

            map[jsonName] = binding;
            map[property.Name] = binding;
        }

        return map;
    }

    private static bool ShouldPreserveDictionaryKeys(Type targetType)
    {
        targetType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        return _preserveDictionaryKeysCache.GetOrAdd(targetType, static type =>
        {
            if (type == typeof(object) || type == typeof(DataDictionary))
                return true;

            if (typeof(IDictionary).IsAssignableFrom(type))
                return true;

            return type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDictionary<,>));
        });
    }

    private static Type? GetEnumerableElementType(Type targetType)
    {
        return _enumerableElementTypeCache.GetOrAdd(targetType, static type =>
        {
            if (type == typeof(string) || ShouldPreserveDictionaryKeys(type))
                return null;

            if (type.IsArray)
                return type.GetElementType();

            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                return type.GetGenericArguments()[0];

            return type.GetInterfaces()
                .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                .Select(i => i.GetGenericArguments()[0])
                .FirstOrDefault();
        });
    }

    public static void RemoveSensitiveData(this DataDictionary extendedData)
    {
        List<string>? removeKeys = null;
        foreach (string key in extendedData.Keys)
        {
            if (key.StartsWith('-'))
                (removeKeys ??= []).Add(key);
        }

        if (removeKeys is null)
            return;

        foreach (string key in removeKeys)
            extendedData.Remove(key);
    }
}
