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
        return extendedData.GetValue<T>(key, new SystemTextJsonSerializer(options));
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
                {
                    object? s = jsonElement.ValueKind switch
                    {
                        JsonValueKind.String => jsonElement.GetString(),
                        JsonValueKind.Number => jsonElement.GetRawText(),
                        JsonValueKind.True => "true",
                        JsonValueKind.False => "false",
                        JsonValueKind.Null => null,
                        _ => jsonElement.GetRawText()
                    };

                    return (T?)s;
                }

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

        if (data is Dictionary<string, object?> dictionary)
        {
            try
            {
                return ConvertThroughJson<T>(NormalizeValueForType(dictionary, typeof(T)), serializer);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
            {
                // Ignored - fall through to next handler.
            }
        }

        // List<object?> from ObjectToInferredTypesConverter (for array values)
        if (data is List<object?> list)
        {
            try
            {
                return ConvertThroughJson<T>(NormalizeValueForType(list, typeof(T)), serializer);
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

        // Fallback: attempt direct type conversion
        try
        {
            if (data != null)
                return data.ToType<T>();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or InvalidCastException or ArgumentException)
        {
            // Ignored - preserve legacy GetValue<T> behavior: failed conversion returns default.
        }

        return default;
    }

    private static T? ConvertThroughJson<T>(object? value, ITextSerializer serializer)
    {
        using var stream = new MemoryStream();
        serializer.Serialize(value, stream);
        stream.Position = 0;
        return serializer.Deserialize<T>(stream);
    }

    private sealed record JsonPropertyBinding(string JsonName, Type PropertyType);

    private static readonly ConcurrentDictionary<Type, Dictionary<string, JsonPropertyBinding>> _propertyMaps = new();
    private static readonly ConcurrentDictionary<Type, Type?> _elementTypes = new();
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
            Type? elementType = _elementTypes.GetOrAdd(targetType, GetEnumerableElementType);
            if (elementType is null || elementType == typeof(object))
                return list;

            return NormalizeListForType(list, elementType);
        }

        return value;
    }

    private static List<object?> NormalizeListForType(List<object?> list, Type elementType)
    {
        List<object?>? normalized = null;
        for (int index = 0; index < list.Count; index++)
        {
            object? normalizedItem = NormalizeValueForType(list[index], elementType);
            if (ReferenceEquals(normalizedItem, list[index]))
                continue;

            normalized ??= [.. list];
            normalized[index] = normalizedItem;
        }

        return normalized ?? list;
    }

    /// <summary>
    /// Renames legacy property names to the current ones. Data that already uses the current names is returned as is.
    /// </summary>
    private static Dictionary<string, object?> NormalizeDictionaryForType(Dictionary<string, object?> dictionary, Type targetType)
    {
        Dictionary<string, JsonPropertyBinding> propertyMap = _propertyMaps.GetOrAdd(targetType, CreatePropertyMap);
        if (propertyMap.Count == 0)
            return dictionary;

        Dictionary<string, object?>? normalized = null;
        int unchangedCount = 0;

        foreach ((string key, object? value) in dictionary)
        {
            string name = key;
            object? normalizedValue = value;
            if (propertyMap.TryGetValue(key, out JsonPropertyBinding? property))
            {
                name = property.JsonName;
                normalizedValue = NormalizeValueForType(value, property.PropertyType);
            }

            if (normalized is null)
            {
                if (String.Equals(key, name, StringComparison.Ordinal) && ReferenceEquals(value, normalizedValue))
                {
                    unchangedCount++;
                    continue;
                }

                normalized = new Dictionary<string, object?>(dictionary.Count, StringComparer.OrdinalIgnoreCase);
                foreach ((string unchangedKey, object? unchangedValue) in dictionary.Take(unchangedCount))
                    normalized[unchangedKey] = unchangedValue;
            }

            // The current name wins when the data has both.
            bool isLegacyName = !String.Equals(key, name, StringComparison.OrdinalIgnoreCase);
            if (isLegacyName && dictionary.Keys.Contains(name, StringComparer.OrdinalIgnoreCase))
                continue;

            normalized[name] = normalizedValue;
        }

        return normalized ?? dictionary;
    }

    private static Dictionary<string, JsonPropertyBinding> CreatePropertyMap(Type targetType)
    {
        var map = new Dictionary<string, JsonPropertyBinding>(StringComparer.OrdinalIgnoreCase);
        if (ShouldPreserveDictionaryKeys(targetType))
            return map;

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

        if (targetType == typeof(object) || targetType == typeof(DataDictionary))
            return true;

        if (typeof(IDictionary).IsAssignableFrom(targetType))
            return true;

        return targetType.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDictionary<,>));
    }

    private static Type? GetEnumerableElementType(Type targetType)
    {
        if (targetType == typeof(string) || ShouldPreserveDictionaryKeys(targetType))
            return null;

        if (targetType.IsArray)
            return targetType.GetElementType();

        if (targetType.IsGenericType && targetType.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            return targetType.GetGenericArguments()[0];

        return targetType.GetInterfaces()
            .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            .Select(i => i.GetGenericArguments()[0])
            .FirstOrDefault();
    }

    public static void RemoveSensitiveData(this DataDictionary extendedData)
    {
        string[] removeKeys = [.. extendedData.Keys.Where(k => k.StartsWith('-'))];
        foreach (string key in removeKeys)
            extendedData.Remove(key);
    }
}
