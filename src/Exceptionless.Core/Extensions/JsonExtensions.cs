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

        int start = value[0] == '\uFEFF' ? 1 : 0;
        for (int i = start; i < value.Length; i++)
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
    /// Determines the JSON type of a UTF-8 byte span (Object, Array, or None), skipping any UTF-8 BOM and leading whitespace.
    /// </summary>
    public static JsonType GetJsonType(this ReadOnlySpan<byte> value)
    {
        if (value.IsEmpty)
            return JsonType.None;

        int start = value.Length >= 3 && value[0] == 0xEF && value[1] == 0xBB && value[2] == 0xBF ? 3 : 0;
        for (int i = start; i < value.Length; i++)
        {
            byte b = value[i];
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                continue;

            if (b == (byte)'{')
                return JsonType.Object;

            if (b == (byte)'[')
                return JsonType.Array;

            break;
        }

        return JsonType.None;
    }


}

public enum JsonType : byte
{
    None,
    Object,
    Array
}
