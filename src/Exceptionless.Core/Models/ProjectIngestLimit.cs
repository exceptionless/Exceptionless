namespace Exceptionless.Core.Models;

/// <summary>
/// An optional monthly event cap for one project.
/// </summary>
public class ProjectIngestLimit
{
    public ProjectIngestLimitType Type { get; set; }

    /// <summary>
    /// The number of events the project can accept each month when the type is fixed.
    /// </summary>
    public int? FixedLimit { get; set; }

    /// <summary>
    /// The share (0-100) of the organization's monthly event allowance, including bonus events, when the type is a percentage.
    /// </summary>
    public decimal? PercentOfOrganizationLimit { get; set; }

    /// <summary>
    /// Gets the number of events the project can accept each month, or null when the cap does not apply.
    /// </summary>
    /// <param name="organizationLimit">The organization's monthly event allowance. A negative value is unlimited.</param>
    public int? GetEventLimit(int organizationLimit)
    {
        int? limit = Type switch
        {
            ProjectIngestLimitType.Fixed when FixedLimit > 0 => FixedLimit,
            ProjectIngestLimitType.PercentOfOrganizationLimit when PercentOfOrganizationLimit is > 0 and <= 100 && organizationLimit >= 0
                => Decimal.ToInt32(Decimal.Ceiling(organizationLimit * PercentOfOrganizationLimit.Value / 100)),
            _ => null
        };

        return limit > organizationLimit && organizationLimit >= 0 ? organizationLimit : limit;
    }
}

public enum ProjectIngestLimitType
{
    Fixed = 0,
    PercentOfOrganizationLimit = 1
}
