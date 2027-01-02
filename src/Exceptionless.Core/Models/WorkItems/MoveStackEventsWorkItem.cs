namespace Exceptionless.Core.Models.WorkItems;

/// <summary>Moves the events of stacks after they were merged into another stack or separated from it.</summary>
public record MoveStackEventsWorkItem
{
    public required string OrganizationId { get; init; }
    public required string ProjectId { get; init; }

    /// <summary>The stacks that were merged, or the one that was separated.</summary>
    public required IReadOnlyCollection<string> StackIds { get; init; }

    /// <summary>The stack they were merged into or separated from.</summary>
    public required string TargetStackId { get; init; }

    /// <summary>For a separated stack, when it was merged. Events since then were only counted on the target.</summary>
    public DateTime? SeparatedFromMergeUtc { get; init; }
}
