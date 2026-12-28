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

    /// <summary>
    /// The most events this project can save each month as a percentage of the organization's limit. It has no effect while the organization is unlimited. The lower limit applies when max_events_per_month is also set. Null removes it.
    /// </summary>
    [Range(1, 100)]
    public int? MaxEventsPercent { get; set; }
}
