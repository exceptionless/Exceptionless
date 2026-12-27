namespace Exceptionless.Core.Models.WorkItems;

public record OrganizationBudgetAlertWorkItem
{
    public required string OrganizationId { get; init; }
}
