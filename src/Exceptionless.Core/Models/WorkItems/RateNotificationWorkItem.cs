namespace Exceptionless.Core.Models.WorkItems;

public record RateNotificationWorkItem
{
    public required string ProjectId { get; init; }
    public required string UserId { get; init; }
    public required string RuleKey { get; init; }
    public required long EventCount { get; init; }
    public required DateTime ReachedUtc { get; init; }
}
