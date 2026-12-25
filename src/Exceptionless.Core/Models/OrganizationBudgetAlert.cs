namespace Exceptionless.Core.Models;

/// <summary>
/// A monthly usage threshold that an organization has reached.
/// </summary>
public record OrganizationBudgetAlert
{
    public required DateTime MonthUtc { get; init; }
    public required int Threshold { get; init; }
    public required int CurrentEventCount { get; init; }
    public required int EventLimit { get; init; }
}
