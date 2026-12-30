using System.ComponentModel.DataAnnotations;

namespace Exceptionless.Core.Models;

/// <summary>
/// A deployment environment that a project has chosen to list, such as production or staging.
/// </summary>
public class ProjectEnvironment
{
    /// <summary>
    /// The environment name in the exact casing that was entered.
    /// </summary>
    [Required]
    [StringLength(64, MinimumLength = 1)]
    public string Name { get; set; } = null!;

    /// <summary>
    /// If true, events from this environment can send notifications.
    /// </summary>
    public bool Notify { get; set; } = true;

    public DateTime CreatedUtc { get; set; }
}
