using System.Text.Json;

namespace Exceptionless.Core.Extensions;

/// <summary>
/// Extension methods for JSON operations using System.Text.Json.
/// For JsonNode/JsonObject operations, see <see cref="JsonNodeExtensions"/>.
/// </summary>
public static class JsonExtensions
{
    /// <summary>
    /// Returns a string property, or null when the object, property, or value is not a string.
    /// </summary>
    public static string? GetStringProperty(this JsonElement data, string name)
        => data.ValueKind is JsonValueKind.Object && data.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>
    /// Checks if a string contains JSON content (starts with { or [).
    /// </summary>
    public static bool IsJson(this string value)
    {
        return value.GetJsonType() != JsonType.None;
    }

    /// <summary>
    /// Determines the JSON type of a string (Object, Array, or None).
    /// </summary>
    public static JsonType GetJsonType(this string value)
    {
        if (String.IsNullOrEmpty(value))
            return JsonType.None;

        for (int i = 0; i < value.Length; i++)
        {
            if (Char.IsWhiteSpace(value[i]))
                continue;

            if (value[i] == '{')
                return JsonType.Object;

            if (value[i] == '[')
                return JsonType.Array;

            break;
        }

        return JsonType.None;
    }

    /// <summary>
    /// Determines the JSON type of UTF-8 text (Object, Array, or None).
    /// </summary>
    public static JsonType GetJsonType(this ReadOnlySpan<byte> utf8Value)
    {
        return utf8Value.TrimStart(" \t\r\n"u8) switch
        {
            [(byte)'{', ..] => JsonType.Object,
            [(byte)'[', ..] => JsonType.Array,
            _ => JsonType.None
        };
    }
}

public enum JsonType : byte
{
    None,
    Object,
    Array
}
