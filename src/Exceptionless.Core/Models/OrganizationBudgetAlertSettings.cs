namespace Exceptionless.Core.Models;

public record OrganizationBudgetAlertSettings
{
    public bool Enabled { get; set; }

    /// <summary>
    /// Percentages (1-99) of the monthly event allowance, including bonus events.
    /// </summary>
    public SortedSet<int> Thresholds { get; set; } = [];
}
