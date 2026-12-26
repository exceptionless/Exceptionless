using System.ComponentModel.DataAnnotations;

namespace Exceptionless.Web.Models;

public record UpdateProject
{
    public string Name { get; set; } = null!;
    public bool DeleteBotDataEnabled { get; set; }
    public List<string>? PromotedTabs { get; set; }

    /// <summary>
    /// The most events this project can save each month. Events over the limit are blocked. Null removes the limit, and the organization's limit always applies.
    /// </summary>
    [Range(1, Int32.MaxValue)]
    public int? MaxEventsPerMonth { get; set; }
}
