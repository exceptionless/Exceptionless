using System.ComponentModel.DataAnnotations;

namespace Exceptionless.Web.Models;

public record UpdateOrganization
{
    [Required]
    public string Name { get; set; } = null!;

    public SortedSet<int> BudgetAlertThresholds { get; set; } = [];
}
