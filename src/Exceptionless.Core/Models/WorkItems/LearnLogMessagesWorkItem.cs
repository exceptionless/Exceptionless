namespace Exceptionless.Core.Models.WorkItems;

/// <summary>Finds the variable parts of a project's log messages, once one of its log sources has started many stacks.</summary>
public record LearnLogMessagesWorkItem
{
    public required string OrganizationId { get; init; }
    public required string ProjectId { get; init; }
}
