using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Validation;

namespace Exceptionless.Core.Serialization;

/// <summary>Preserves older clients' unstructured root properties when they do not use the new native shapes.</summary>
internal static partial class EventTelemetryReader
{
    private static readonly JsonSerializerOptions _options = new() { PropertyNameCaseInsensitive = true };
    private static readonly HashSet<string> _fields = new(StringComparer.OrdinalIgnoreCase)
    {
        "outcome", "result", "parent_reference_id", "root_reference_id", "measurements", "labels"
    };

    // Only the inbound parser uses this modifier. Native models retain their typed API and storage contracts.
    public static void CaptureTelemetryProperties(JsonTypeInfo typeInfo)
    {
        if (!typeof(Event).IsAssignableFrom(typeInfo.Type))
            return;

        for (int i = typeInfo.Properties.Count - 1; i >= 0; i--)
            if (_fields.Contains(typeInfo.Properties[i].Name))
                typeInfo.Properties.RemoveAt(i);
    }

    /// <summary>Reads a native value only when it would also pass pipeline validation, so anything else stays in <see cref="Event.Data"/>.</summary>
    public static bool TryRead(Event ev, string name, JsonElement value)
    {
        // The reference is needed to detect an event that names itself as its parent.
        var candidate = new Event { Data = null, ReferenceId = ev.ReferenceId };
        try
        {
            switch (name.Replace("_", "").ToLowerInvariant())
            {
                case "outcome" when value.ValueKind == JsonValueKind.String:
                    candidate.Outcome = value.GetString();
                    break;
                case "result" when value.ValueKind == JsonValueKind.String:
                    candidate.Result = value.GetString();
                    break;
                case "parentreferenceid" when value.ValueKind == JsonValueKind.String:
                    candidate.ParentReferenceId = value.GetString();
                    break;
                case "rootreferenceid" when value.ValueKind == JsonValueKind.String:
                    candidate.RootReferenceId = value.GetString();
                    break;
                case "measurements" when value.ValueKind == JsonValueKind.Array:
                    candidate.Measurements = value.Deserialize<List<EventMeasurement>>(_options);
                    break;
                case "labels" when value.ValueKind == JsonValueKind.Object:
                    candidate.Labels = value.Deserialize<Dictionary<string, string>>(_options);
                    break;
                default:
                    return false;
            }
        }
        catch (JsonException)
        {
            // This property was previously extension data; preserve its original value.
            return false;
        }

        if (EventTelemetryValidation.GetErrors(candidate).Count > 0)
            return false;

        ev.Outcome = candidate.Outcome ?? ev.Outcome;
        ev.Result = candidate.Result ?? ev.Result;
        ev.ParentReferenceId = candidate.ParentReferenceId ?? ev.ParentReferenceId;
        ev.RootReferenceId = candidate.RootReferenceId ?? ev.RootReferenceId;
        ev.Measurements = candidate.Measurements ?? ev.Measurements;
        ev.Labels = candidate.Labels ?? ev.Labels;
        return true;
    }

    public static bool IsReference(string? value) => value is not null && ReferencePattern().IsMatch(value);

    [GeneratedRegex("^[a-zA-Z0-9-]{8,100}$")]
    private static partial Regex ReferencePattern();
}
