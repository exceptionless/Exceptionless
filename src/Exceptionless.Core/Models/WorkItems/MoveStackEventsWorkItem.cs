namespace Exceptionless.Core.Models.WorkItems;

/// <summary>Moves a stack's events after it was merged into another stack or separated from it.</summary>
public record MoveStackEventsWorkItem
{
    public required string OrganizationId { get; init; }
    public required string ProjectId { get; init; }

    /// <summary>The stack that was merged or separated.</summary>
    public required string StackId { get; init; }

    /// <summary>The stack it was merged into or separated from.</summary>
    public required string TargetStackId { get; init; }

    /// <summary>For a separated stack, when it was merged. Events since then were only counted on the target.</summary>
    public DateTime? SeparatedFromMergeUtc { get; init; }
}
