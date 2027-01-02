namespace Exceptionless.Core.Models.WorkItems;

/// <summary>Merges a stack into another one whose errors turned out to be the same problem after stacking or its rules changed.</summary>
public record MergeStacksWorkItem
{
    public required string OrganizationId { get; init; }
    public required string ProjectId { get; init; }
    public required string TargetStackId { get; init; }
    public required string SourceStackId { get; init; }
}
