using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;

namespace Exceptionless.Core.Serialization;

/// <summary>
/// Configures <see cref="Event"/> deserialization so known <c>@</c>-prefixed data objects
/// (both inside <see cref="Event.Data"/> and at the JSON root) deserialize directly into their
/// strongly-typed model classes in a single UTF-8 pass instead of building untyped dictionaries.
/// </summary>
internal static class KnownEventDataModifier
{
    public static void ConfigureEventDataProperties(JsonTypeInfo typeInfo)
    {
        if (typeInfo.Kind != JsonTypeInfoKind.Object || !typeof(Event).IsAssignableFrom(typeInfo.Type))
            return;

        var objectConverter = GetObjectConverter(typeInfo.Options);

        for (int i = 0; i < typeInfo.Properties.Count; i++)
        {
            var property = typeInfo.Properties[i];
            if (property.AttributeProvider is PropertyInfo { Name: nameof(Event.Data) })
            {
                property.CustomConverter = new EventDataDictionaryConverter(objectConverter);
                break;
            }
        }

        foreach (var (key, targetType) in EventDataNormalizer.MappedObjectDataTypes)
        {
            string capturedKey = key;
            var rootProperty = typeInfo.CreateJsonPropertyInfo(typeof(object), capturedKey);
            rootProperty.Get = null;
            rootProperty.ShouldSerialize = static (_, _) => false;
            rootProperty.CustomConverter = new KnownEventDataValueConverter(targetType, objectConverter);
            rootProperty.Set = (instance, value) => ((Event)instance).AddRootDataEntry(capturedKey, value);
            typeInfo.Properties.Add(rootProperty);
        }
    }

    private static ObjectToInferredTypesConverter GetObjectConverter(JsonSerializerOptions options)
    {
        foreach (var converter in options.Converters)
        {
            if (converter is ObjectToInferredTypesConverter inferredConverter)
                return inferredConverter;
        }

        return new ObjectToInferredTypesConverter();
    }

    private sealed class EventDataDictionaryConverter(ObjectToInferredTypesConverter objectConverter) : JsonConverter<DataDictionary>
    {
        private CachedTypeInfos? _typeInfos;

        public override DataDictionary? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
                return null;

            if (reader.TokenType != JsonTokenType.StartObject)
                throw new JsonException($"Expected StartObject token when reading {nameof(DataDictionary)}, got {reader.TokenType}.");

            var data = new DataDictionary();
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                    return data;

                if (reader.TokenType != JsonTokenType.PropertyName)
                    throw new JsonException($"Expected PropertyName token when reading {nameof(DataDictionary)}, got {reader.TokenType}.");

                if (TryMatchKnownKey(ref reader, options, out string? knownKey, out JsonTypeInfo? targetTypeInfo))
                {
                    if (!reader.Read())
                        throw new JsonException($"Unexpected end of JSON while reading {nameof(DataDictionary)}.");

                    data[knownKey!] = targetTypeInfo is not null && reader.TokenType == JsonTokenType.StartObject && ShouldBindDirectly(ref reader, targetTypeInfo.Type)
                        ? ReadTypedOrFallback(ref reader, targetTypeInfo, objectConverter, options)
                        : objectConverter.Read(ref reader, typeof(object), options);
                    continue;
                }

                string key = reader.GetString() ?? String.Empty;
                if (!reader.Read())
                    throw new JsonException($"Unexpected end of JSON while reading {nameof(DataDictionary)}.");

                if (reader.TokenType == JsonTokenType.StartObject
                    && key.Length > 0
                    && key[0] == '@'
                    && EventDataNormalizer.TryGetMappedObjectType(key, out Type? targetType)
                    && ShouldBindDirectly(ref reader, targetType))
                {
                    data[key] = ReadTypedOrFallback(ref reader, options.GetTypeInfo(targetType), objectConverter, options);
                    continue;
                }

                data[key] = objectConverter.Read(ref reader, typeof(object), options);
            }

            throw new JsonException($"Unexpected end of JSON while reading {nameof(DataDictionary)}.");
        }

        private bool TryMatchKnownKey(ref Utf8JsonReader reader, JsonSerializerOptions options, out string? knownKey, out JsonTypeInfo? targetTypeInfo)
        {
            if (reader.HasValueSequence || reader.ValueSpan.IsEmpty || reader.ValueSpan[0] != (byte)'@')
            {
                knownKey = null;
                targetTypeInfo = null;
                return false;
            }

            var typeInfos = _typeInfos ??= new CachedTypeInfos(options);

            if (reader.ValueTextEquals("@error"u8)) { knownKey = Event.KnownDataKeys.Error; targetTypeInfo = typeInfos.Error; return true; }
            if (reader.ValueTextEquals("@request"u8)) { knownKey = Event.KnownDataKeys.RequestInfo; targetTypeInfo = typeInfos.RequestInfo; return true; }
            if (reader.ValueTextEquals("@environment"u8)) { knownKey = Event.KnownDataKeys.EnvironmentInfo; targetTypeInfo = typeInfos.EnvironmentInfo; return true; }
            if (reader.ValueTextEquals("@user"u8)) { knownKey = Event.KnownDataKeys.UserInfo; targetTypeInfo = typeInfos.UserInfo; return true; }
            if (reader.ValueTextEquals("@version"u8)) { knownKey = Event.KnownDataKeys.Version; targetTypeInfo = null; return true; }
            if (reader.ValueTextEquals("@level"u8)) { knownKey = Event.KnownDataKeys.Level; targetTypeInfo = null; return true; }
            if (reader.ValueTextEquals("@submission_client"u8)) { knownKey = Event.KnownDataKeys.SubmissionClient; targetTypeInfo = typeInfos.SubmissionClient; return true; }
            if (reader.ValueTextEquals("@submission_method"u8)) { knownKey = Event.KnownDataKeys.SubmissionMethod; targetTypeInfo = null; return true; }
            if (reader.ValueTextEquals("@user_description"u8)) { knownKey = Event.KnownDataKeys.UserDescription; targetTypeInfo = typeInfos.UserDescription; return true; }
            if (reader.ValueTextEquals("@simple_error"u8)) { knownKey = Event.KnownDataKeys.SimpleError; targetTypeInfo = typeInfos.SimpleError; return true; }
            if (reader.ValueTextEquals("@location"u8)) { knownKey = Event.KnownDataKeys.Location; targetTypeInfo = typeInfos.Location; return true; }
            if (reader.ValueTextEquals("@stack"u8)) { knownKey = Event.KnownDataKeys.ManualStackingInfo; targetTypeInfo = typeInfos.ManualStackingInfo; return true; }
            if (reader.ValueTextEquals("@trace"u8)) { knownKey = Event.KnownDataKeys.TraceLog; targetTypeInfo = null; return true; }

            knownKey = null;
            targetTypeInfo = null;
            return false;
        }

        public override void Write(Utf8JsonWriter writer, DataDictionary value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            var keyPolicy = options.DictionaryKeyPolicy;
            foreach (var kvp in value)
            {
                string propertyName = keyPolicy is not null ? keyPolicy.ConvertName(kvp.Key) : kvp.Key;
                if (kvp.Value is null)
                {
                    writer.WriteNull(propertyName);
                }
                else if (kvp.Value is JsonElement element)
                {
                    writer.WritePropertyName(propertyName);
                    element.WriteTo(writer);
                }
                else
                {
                    writer.WritePropertyName(propertyName);
                    JsonSerializer.Serialize(writer, kvp.Value, kvp.Value.GetType(), options);
                }
            }
            writer.WriteEndObject();
        }

        private sealed class CachedTypeInfos(JsonSerializerOptions options)
        {
            public readonly JsonTypeInfo Error = options.GetTypeInfo(typeof(Error));
            public readonly JsonTypeInfo SimpleError = options.GetTypeInfo(typeof(SimpleError));
            public readonly JsonTypeInfo RequestInfo = options.GetTypeInfo(typeof(RequestInfo));
            public readonly JsonTypeInfo EnvironmentInfo = options.GetTypeInfo(typeof(EnvironmentInfo));
            public readonly JsonTypeInfo UserInfo = options.GetTypeInfo(typeof(UserInfo));
            public readonly JsonTypeInfo UserDescription = options.GetTypeInfo(typeof(UserDescription));
            public readonly JsonTypeInfo Location = options.GetTypeInfo(typeof(Location));
            public readonly JsonTypeInfo ManualStackingInfo = options.GetTypeInfo(typeof(ManualStackingInfo));
            public readonly JsonTypeInfo SubmissionClient = options.GetTypeInfo(typeof(SubmissionClient));
        }
    }

    private sealed class KnownEventDataValueConverter(Type targetType, ObjectToInferredTypesConverter objectConverter) : JsonConverter<object?>
    {
        private JsonTypeInfo? _typeInfo;

        public override bool HandleNull => true;

        public override object? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.StartObject && ShouldBindDirectly(ref reader, targetType))
                return ReadTypedOrFallback(ref reader, _typeInfo ??= options.GetTypeInfo(targetType), objectConverter, options);

            return objectConverter.Read(ref reader, typeof(object), options);
        }

        public override void Write(Utf8JsonWriter writer, object? value, JsonSerializerOptions options)
        {
            objectConverter.Write(writer, value, options);
        }
    }

    private delegate bool ReaderPredicate(ref Utf8JsonReader reader);

    /// <summary>
    /// Keys that pipeline plugins may leave unrewritten (<c>@user</c>, <c>@user_description</c>,
    /// <c>@stack</c>, <c>@location</c>, <c>@submission_client</c>) must preserve client-submitted
    /// non-canonical key casing (e.g., legacy PascalCase <c>Identity</c>) and extra fields when
    /// stored and returned by the API. Bind directly to the typed model only when all top-level keys
    /// are already canonical lowercase; otherwise preserve the original dictionary representation.
    /// </summary>
    private static bool ShouldBindDirectly(ref Utf8JsonReader reader, Type targetType)
    {
        if (targetType == typeof(UserInfo))
        {
            return HasOnlyTopLevelKeys(reader, static (ref Utf8JsonReader r) =>
                r.ValueTextEquals("identity"u8) || r.ValueTextEquals("name"u8) || r.ValueTextEquals("data"u8));
        }

        if (targetType == typeof(UserDescription))
        {
            return HasOnlyTopLevelKeys(reader, static (ref Utf8JsonReader r) =>
                r.ValueTextEquals("email_address"u8) || r.ValueTextEquals("description"u8) || r.ValueTextEquals("data"u8));
        }

        if (targetType == typeof(ManualStackingInfo))
        {
            return HasOnlyTopLevelKeys(reader, static (ref Utf8JsonReader r) =>
                r.ValueTextEquals("title"u8) || r.ValueTextEquals("signature_data"u8));
        }

        if (targetType == typeof(Location))
        {
            return HasOnlyTopLevelKeys(reader, static (ref Utf8JsonReader r) =>
                r.ValueTextEquals("country"u8) || r.ValueTextEquals("level1"u8) || r.ValueTextEquals("level2"u8) || r.ValueTextEquals("locality"u8));
        }

        if (targetType == typeof(SubmissionClient))
        {
            return HasOnlyTopLevelKeys(reader, static (ref Utf8JsonReader r) =>
                r.ValueTextEquals("ip_address"u8) || r.ValueTextEquals("user_agent"u8) || r.ValueTextEquals("version"u8));
        }

        return true;
    }

    private static bool HasOnlyTopLevelKeys(Utf8JsonReader reader, ReaderPredicate isAllowedKey)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
            return false;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
                return true;

            if (reader.TokenType != JsonTokenType.PropertyName)
                return false;

            if (!isAllowedKey(ref reader))
                return false;

            if (!reader.Read())
                return false;

            if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray && !reader.TrySkip())
                return false;
        }

        return false;
    }

    private static object? ReadTypedOrFallback(
        ref Utf8JsonReader reader,
        JsonTypeInfo targetTypeInfo,
        ObjectToInferredTypesConverter objectConverter,
        JsonSerializerOptions options)
    {
        var snapshot = reader;
        try
        {
            return JsonSerializer.Deserialize(ref reader, targetTypeInfo);
        }
        catch (JsonException)
        {
            reader = snapshot;
            return objectConverter.Read(ref reader, typeof(object), options);
        }
    }
}
