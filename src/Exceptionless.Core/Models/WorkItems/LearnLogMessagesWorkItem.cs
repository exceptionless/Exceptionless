namespace Exceptionless.Core.Models.WorkItems;

/// <summary>Finds the variable parts of a log source's messages, once it has started many stacks.</summary>
public record LearnLogMessagesWorkItem
{
    public required string OrganizationId { get; init; }
    public required string ProjectId { get; init; }
    public string? Source { get; init; }
}
