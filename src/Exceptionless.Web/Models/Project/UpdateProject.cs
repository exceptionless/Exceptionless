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
    /// Stores about 1 in 20 events once this project has used half of the events that its organization can store in the current five-minute window, and none once it has used three quarters. The other events are blocked. Sampling never blocks new stacks, regressions, critical events or session events. Off by default. Null does not change it.
    /// </summary>
    public bool? EventSamplingEnabled { get; set; }
}
