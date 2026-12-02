namespace Exceptionless.Web.Models;

public record ProjectStackingSettings
{
    /// <summary>
    /// The stacking version the project groups events with.
    /// </summary>
    public int Version { get; set; }

    /// <summary>
    /// The newest stacking version.
    /// </summary>
    public int LatestVersion { get; set; }

    /// <summary>
    /// The version the project used before its last change, while the transition period is running. During the
    /// transition, an error whose new signature has no stack joins the stack it used to join.
    /// </summary>
    public int? PreviousVersion { get; set; }

    /// <summary>
    /// When the transition period ends, if one is running.
    /// </summary>
    public DateTime? TransitionEndsUtc { get; set; }

    /// <summary>
    /// The project's own stacking rules, one per line. They apply to platform-aware stacking.
    /// </summary>
    public string? Rules { get; set; }

    /// <summary>
    /// The stacking versions a project can use.
    /// </summary>
    public List<StackingVersionInfo> Versions { get; set; } = [];
}

public record StackingVersionInfo
{
    public int Version { get; set; }
    public string Name { get; set; } = null!;
    public string Description { get; set; } = null!;
}

public record UpdateProjectStackingSettings
{
    /// <summary>
    /// The stacking version to use. Omit to keep the current version.
    /// </summary>
    public int? Version { get; set; }

    /// <summary>
    /// The project's stacking rules, one per line. Omit to keep the current rules; send an empty string to remove them.
    /// </summary>
    public string? Rules { get; set; }
}
