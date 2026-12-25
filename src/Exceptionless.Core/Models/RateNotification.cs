using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Exceptionless.Core.Models;

/// <summary>
/// A rule that emails a user when a project receives many events in a short time.
/// </summary>
public record RateNotification
{
    public const int MaximumPerUser = 10;

    /// <summary>
    /// The events to count.
    /// </summary>
    [EnumDataType(typeof(RateNotificationEvents))]
    public RateNotificationEvents Events { get; init; }

    /// <summary>
    /// The number of events that sends the email.
    /// </summary>
    [Range(1, 1_000_000)]
    public int Threshold { get; init; }

    /// <summary>
    /// The number of minutes to count events for: 5, 15, or 30.
    /// </summary>
    [AllowedValues(5, 15, 30)]
    public int WindowMinutes { get; init; }

    /// <summary>
    /// The minimum number of minutes between emails. It is always longer than the window, so the same events never send two emails.
    /// </summary>
    [Range(60, 1440)]
    public int CooldownMinutes { get; init; }

    /// <summary>
    /// Identifies the rule among a user's rules for a project. The cooldown is left out so that changing it does not send another email.
    /// </summary>
    public string GetKey() => $"{Events}:{Threshold}:{WindowMinutes}";
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RateNotificationEvents
{
    Errors,
    All
}
